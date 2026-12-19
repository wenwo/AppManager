using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AppManager.Controls;

namespace AppManager
{
    /// <summary>
    /// 主窗体：无边框圆角 iOS 风格；侧栏 + 双行顶栏(行1 标题+窗口按钮，行2 搜索/视图/整理) + 主内容区(网格/列表)。
    /// 集成扫描、图标加载、分类过滤、自绘右键菜单、快捷中心收纳/还原、配置持久化。
    /// </summary>
    public partial class MainForm : DpiAwareForm, IMessageFilter
    {
        /// <summary>「快捷中心」分类名：常驻侧栏、可添加/拖放、按规则入库。</summary>
        private const string QuickCenter = "快捷中心";
        /// <summary>内容区底部留白高度：与左右侧栏的底部按钮栏同高，列表在此之上结束。</summary>
        private const int ContentFooterH = 44;

        private AppConfig config;
        private Scanner scanner;
        private DesktopOrganizer organizer;
        private List<AppInfo> allApps = new List<AppInfo>();

        // 控件
        private SidebarControl sidebar;
        private AppGridControl grid;
        private DragGhostController dragGhost;   // 拖动图标浮层：单个会话，不抢焦点、不拦截命中
        private DragGhostSession dragGhostSession;
        private List<AppInfo> dragGhostApps;     // 本轮拖动快照；只用于落点预检，不参与视觉持有
        private bool dragGhostExternal;          // OLE DoDragDrop 已接管，GiveFeedback 驱动跟随
        private string dragCollectionTarget;     // 本轮内部拖动命中的集合键（供三态反馈复用）
        private string dragCategoryTarget;       // 本轮内部拖动命中的侧栏分类键
        private DragDropIntent dragCollectionIntent;
        private DragDropIntent dragCategoryIntent;
        private ListHeaderStrip headerStrip;   // 列表栏位表头（固定条，不参与网格滚动）
        private CollectionSidebar collectionSidebar;   // 资源分类的第二级集合侧边栏（全部 + 自定义集合）
        private bool collectionSidebarShown;   // 集合侧边栏的期望显示状态；父窗体隐藏时 Visible 会失真
        private CollectionInfoPanel collectionInfo;    // 选中集合后的信息页（封面/名称/简介/进入）
        private string currentCollection;   // 当前选中的集合键（col:父分类/集合名）；空 = 「全部」
        private bool collectionEntered;     // 是否已进入集合内容（false = 停留集合信息页）
        private readonly HashSet<string> expandedCollections = new HashSet<string>(StringComparer.Ordinal);
        private bool revealActiveCollection;    // 仅显式选择/进入/新建时强制展开祖先并滚入视口
        private Dictionary<string, string> pendingCollectionSidebarKeyMap;   // 集合移动后本次重建映射滚动锚点
        private readonly List<string> visibleCollectionKeys = new List<string>();
        private sealed class CollectionRow
        {
            public ResourceCollection Collection;
            public string Key = string.Empty;
            public string Path = string.Empty;
            public int Depth;
            public bool HasChildren;
            public bool Expanded;
        }
        private SearchField search;
        private MiniMusicPlayerControl miniMusic;
        private MusicPlaybackSession musicSession;   // 音乐播放唯一会话：完整/迷你播放器共享
        private int musicOpenGeneration;   // 只认最后一次双击打开请求，分类切换或改播其它歌曲时丢弃旧查询
        private long videoMusicRequestGeneration;   // 打开视频时的音乐播放代次，之后的新音乐请求优先
        private System.Windows.Forms.Timer searchDebounce;   // 搜索输入防抖计时器
        private string appliedSearch = string.Empty;
        private bool restoringSearch;
        private ToggleSwitch viewToggle;
        private Label toggleLabel;
        private RoundButton organizeBtn;
        private RoundButton addBtn;
        private IconButton settingsBtn;   // 标题行：进入设置页
        private IconButton minBtn;
        private IconButton maxBtn;
        private IconButton closeBtn;
        private bool formMaximized;
        private bool resizeCursorPending;
        private bool resizingWindow;
        private Rectangle formRestoreBounds;
        private SettingsPage settingsPage; // 设置页（独立页面，覆盖主内容区）
        private LayoutBackupPanel layoutBackupPanel;   // 设置页右侧「布局备份」
        private DatabasePanel databasePanel;           // 设置页右侧「操作记录与数据」
        private ImportHistoryDialog importHistoryPanel; // 设置页右侧「导入记录」（嵌入的面板，见 MainForm.Import.cs）
        private bool settingsOpen;         // 是否处于设置页
        private MediaAddPage addPage;      // 资源分类的「添加文件」页（和设置页一样盖在标题行以下，关闭即释放）
        private bool settingsRescan;       // 设置页「重新扫描」发起的扫描尚未结束（结束时回传结果）
        private ImageViewerControl imageViewer;  // 图片查看器：双击照片后替换列表区域展示大图
        private TextViewerControl textViewer;   // 文本查看器：双击文本资源后替换列表区域展示文本
        private ArchiveViewerControl archiveViewer;   // 压缩包查看器：双击压缩包资源后替换列表区域列出内容
        private VideoPlayerControl videoPlayer;  // 视频播放器：双击视频后替换列表区域播放
        private MusicPlayerControl musicPlayer;  // 音乐播放器：双击音乐后在列表区域直接播放
        private NotifyIcon tray;          // 系统托盘图标（常驻）
        private bool exiting;             // 真正退出标志：为真时关闭不再拦截为「关闭时隐藏到托盘」
        private bool trayTipShown;        // 首次关闭时隐藏到托盘的气泡提示只弹一次
        private Label countLabel;
        private Label loadingLabel;
        // 底部状态栏：显示当前处理进度（如搬运文件）
        private Panel statusBar;
        private Label statusLabel;
        private IosProgressBar statusProgress;
        private Label statusDetail;   // 每项独立进度详情

        // 自动收录：开始菜单 / 桌面有变化时静默重扫，并把新出现的桌面快捷方式收进快捷中心
        private AutoScanWatcher autoScan;

        // 扫描串行化：正在扫描时再次请求只登记一轮补扫，防止多线程同时回写列表
        private bool scanRunning;
        private bool scanPending;

        // 状态
        private string currentCategory = "常用";
        private SidebarControl.ContentMode contentMode = SidebarControl.ContentMode.Software;
        // 软件模式下上次选中的分类：切到资源模式再切回时恢复，避免丢失浏览位置
        private string lastSoftwareCategory = "常用";
        private bool _ready = false;
        private bool restoringViewToggle;   // 程序恢复分类视图偏好：开关只更新外观，不落盘也不重复取图标
        private int categoryTotal = 0;
        private volatile int iconGen = 0;   // 图标加载代号：换列表即自增，使旧加载任务自动失效
        private int refreshPending = 0; // 图标重绘合并标志，0=无待处理请求
        private System.Windows.Forms.Timer iconFlushTimer;               // 图标局部刷新合并定时器（80ms）
        private readonly List<AppInfo> iconDirty = new List<AppInfo>();  // 待局部刷新的图标条目
        private readonly HashSet<Tuple<AppInfo, bool>> iconQueued = new HashSet<Tuple<AppInfo, bool>>();

        // 集合封面后台解码：进行中/已失败（本会话）去重，避免每张封面在 UI 线程同步解码原图
        private readonly HashSet<string> coverPending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> coverFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private bool selfTestRunning;   // 设置页自测防重入
        private int pendingAutoStash;
        private bool desktopOperationRunning;
        private bool moveIntoFolderRunning;
        private FormWindowState preTrayWindowState = FormWindowState.Normal;   // 收托盘前的窗口状态（用于恢复最大化）

        // 当前网格展示的条目顺序（拖拽排序的落盘依据）＋ 侧栏条目快照（分类重排的下标映射）
        private List<AppInfo> shownApps = new List<AppInfo>();
        private List<SidebarControl.SidebarItem> sidebarItems;

        // 列表表头点击排序状态：null=默认顺序（含拖拽排序落盘顺序）；排序激活时禁用拖动排序（语义冲突）
        private string listSortColumn;
        private bool listSortAsc = true;

        // AddedItems 热路径查找索引：路径（OrdinalIgnoreCase）→ 该路径下的记录列表；
        // 任何对 config.AddedItems 的结构性修改都必须调用 InvalidateAddedIndex 使其失效。
        private Dictionary<string, List<AddedEntry>> addedIndex;
        private Dictionary<string, List<AddedEntry>> addedOriginIndex;
        private bool addedIndexDirty = true;

        // 拖动窗体
        [DllImport("user32.dll")]
        private static extern int SendMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        private const int WM_NCMOUSEMOVE = 0xA0;
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_SIZING = 0x0214;
        private const int HTCAPTION = 2;
        private const int WM_SETCURSOR = 0x0020;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_EXITSIZEMOVE = 0x0232;
        private const int HTLEFT = 10;
        private const int HTRIGHT = 11;
        private const int HTTOP = 12;
        private const int HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14;
        private const int HTBOTTOM = 15;
        private const int HTBOTTOMLEFT = 16;
        private const int HTBOTTOMRIGHT = 17;
        private const int WMSZ_LEFT = 1;
        private const int WMSZ_TOP = 3;
        private const int WMSZ_TOPLEFT = 4;
        private const int WMSZ_BOTTOMLEFT = 7;

        // 无边框窗体默认不含「最大化/最小化框」样式，缺少 WS_MINIMIZEBOX 时点击任务栏图标无法最小化
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int WM_CANCELMODE = 0x001F;
        private const int WM_SIZE = 0x0005;
        private const int SIZE_MINIMIZED = 1;
        private const int SC_MINIMIZE = 0xF020;
        private const int SC_MAXIMIZE = 0xF030;
        private const int SC_RESTORE = 0xF120;
        private const int WM_MOUSEWHEEL = 0x020A;

        // Windows 11 系统圆角（边缘平滑，避免 Region 锯齿）
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("ntdll.dll")]
        private static extern int RtlGetVersion(ref OSVERSIONINFOEX info);
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        // 从 exe 内嵌图标资源按指定尺寸取图：支持 PNG 压缩的 256px 条目（Icon 类自身无法解析）
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint PrivateExtractIcons(string fileName, int iconIndex, int cxIcon, int cyIcon,
            IntPtr[] icons, int[] iconIds, uint iconsCount, uint flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OSVERSIONINFOEX
        {
            public int dwOSVersionInfoSize;
            public int dwMajorVersion;
            public int dwMinorVersion;
            public int dwBuildNumber;
            public int dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        public MainForm(AppConfig cfg)
        {
            config = cfg;
            scanner = new Scanner(cfg);
            organizer = new DesktopOrganizer(cfg);
            BindDatabaseErrors();

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1080, 680);
            BackColor = Theme.Background;
            DoubleBuffered = true;
            Font = Theme.BodyFont;
            Text = "应用中心";
            // 不显式设置 Icon 时，WinForms 会把内置默认图标（彩色方块）画到窗口和任务栏按钮上。
            Icon = ResolveAppIcon();
            AllowDrop = true;   // 窗体空白区（顶栏等）也接受外部拖入
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Application.AddMessageFilter(this);   // 按光标位置把滚轮消息路由到侧栏
            BuildControls();
            InitializeImportUi();
            LayoutControls();
            BuildTray();
            StartAutoScan();
            RecoverImports();
            InitializeDpiScaling();
            _ready = true;
            MinimumSize = new Size(Dpi(960), Dpi(560));
            UpdateRegion();
            SeparateCrossModeCategories();
            MigrateSoftwareFiles();
            StartLegacyStoreMigration();   // 旧版存储位置里的资源条目：询问后后台搬进资源存储位置
            RebuildSidebar();
            // 先展示上次扫描的磁盘缓存（启动即有内容可看），随后统一走后台异步扫描补最新结果；
            // 不再在 UI 线程同步 ScanAll（冷启动 shell:AppsFolder 枚举可达数百毫秒）
            List<AppInfo> cached = ScanCache.Load();
            if (cached.Count > 0)
            {
                scanner.ApplyConfig(cached);
                SwapApps(cached);
                RefreshGrid();
                StartScan(false, true);
            }
            else
            {
                StartScan(true, false);
            }
            RestoreMusicState();
        }

        // ===== 任务栏最小化 / 关闭行为 / 系统托盘 =====

        /// <summary>补上最小化框样式：无边框窗体默认缺失 WS_MINIMIZEBOX，导致点击任务栏图标无法最小化收起。</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= WS_MINIMIZEBOX;
                return cp;
            }
        }

        /// <summary>拦截系统最小化命令，兜底保证任务栏点击等入口都能收起为最小化。</summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CANCELMODE)
                CancelGridDragSession();
            else if (m.Msg == WM_SIZE && m.WParam.ToInt32() == SIZE_MINIMIZED)
                CancelGridDragSession();
            if (m.Msg == WM_SETCURSOR && resizingWindow)
            {
                Cursor resizeCursor = ResizeCursor(ResizeHitTest(PointToClient(Cursor.Position)));
                if (resizeCursor != null)
                {
                    Cursor.Current = resizeCursor;
                    m.Result = (IntPtr)1;
                    return;
                }
            }
            if (m.Msg == WM_EXITSIZEMOVE)
                resizingWindow = false;
            if (m.Msg == WM_NCHITTEST && TryHandleResizeHitTest(ref m)) return;
            if (m.Msg == WM_SIZING && TryHandleWindowSizing(ref m)) return;
            if (m.Msg == WM_SYSCOMMAND)
            {
                int command = m.WParam.ToInt32() & 0xFFF0;
                if (command == SC_MINIMIZE)
                {
                    CancelGridDragSession();
                    WindowState = FormWindowState.Minimized;
                    return;
                }
                if (command == SC_MAXIMIZE)
                {
                    if (!IsFormMaximized) MaximizeOnCurrentScreen();
                    return;
                }
                if (command == SC_RESTORE && IsFormMaximized && WindowState == FormWindowState.Normal)
                {
                    RestoreFromMaximized();
                    return;
                }
            }
            base.WndProc(ref m);
        }

        /// <summary>无边框窗体在四边和四角提供系统缩放命中区，由 Windows 显示对应缩放光标。</summary>
        private bool TryHandleResizeHitTest(ref Message m)
        {
            if (IsFormMaximized || playerFullscreen || WindowState != FormWindowState.Normal) return false;
            Point screen = ScreenPointFromLParam(m.LParam);
            int hit = ResizeHitTest(PointToClient(screen));
            if (hit == 0) return false;
            m.Result = (IntPtr)hit;
            return true;
        }

        private static Point ScreenPointFromLParam(IntPtr lParam)
        {
            long packed = lParam.ToInt64();
            return new Point(unchecked((short)(packed & 0xFFFF)), unchecked((short)((packed >> 16) & 0xFFFF)));
        }

        /// <summary>返回四边、四角对应的系统缩放命中码；客户区内部返回 0。</summary>
        private int ResizeHitTest(Point point)
        {
            if (!ClientRectangle.Contains(point)) return 0;
            int edge = Dpi(7);
            int corner = Dpi(15);
            bool left = point.X < edge;
            bool right = point.X >= ClientSize.Width - edge;
            bool top = point.Y < edge;
            bool bottom = point.Y >= ClientSize.Height - edge;
            bool nearLeft = point.X < corner;
            bool nearRight = point.X >= ClientSize.Width - corner;
            bool nearTop = point.Y < corner;
            bool nearBottom = point.Y >= ClientSize.Height - corner;
            if (nearTop && nearLeft) return HTTOPLEFT;
            if (nearTop && nearRight) return HTTOPRIGHT;
            if (nearBottom && nearLeft) return HTBOTTOMLEFT;
            if (nearBottom && nearRight) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            return 0;
        }

        /// <summary>限制普通窗口的最小尺寸；请求尺寸超过当前屏幕工作区时切换为整屏。</summary>
        private bool TryHandleWindowSizing(ref Message m)
        {
            if (IsFormMaximized || playerFullscreen || WindowState != FormWindowState.Normal)
            {
                m.Result = (IntPtr)1;
                return true;
            }
            NativeRect rect = (NativeRect)Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
            Rectangle proposed = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            Rectangle work = Screen.FromControl(this).WorkingArea;
            bool fullscreen;
            Rectangle constrained = ConstrainResizeBounds(proposed, m.WParam.ToInt32(), work, out fullscreen);
            if (fullscreen)
            {
                EnterFormFullscreen();
                m.Result = (IntPtr)1;
                return true;
            }
            if (constrained != proposed)
                Marshal.StructureToPtr(new NativeRect { Left = constrained.Left, Top = constrained.Top, Right = constrained.Right, Bottom = constrained.Bottom }, m.LParam, false);
            return false;
        }

        private Rectangle ConstrainResizeBounds(Rectangle proposed, int resizeEdge, Rectangle work, out bool fullscreen)
        {
            fullscreen = proposed.Width > work.Width || proposed.Height > work.Height;
            if (fullscreen) return work;

            Rectangle result = proposed;
            int minWidth = Math.Min(MinimumSize.Width, work.Width);
            int minHeight = Math.Min(MinimumSize.Height, work.Height);
            bool leftEdge = resizeEdge == WMSZ_LEFT || resizeEdge == WMSZ_TOPLEFT || resizeEdge == WMSZ_BOTTOMLEFT;
            bool topEdge = resizeEdge == WMSZ_TOP || resizeEdge == WMSZ_TOPLEFT;
            if (result.Width < minWidth)
            {
                if (leftEdge) result.X = result.Right - minWidth;
                else result.Width = minWidth;
            }
            if (result.Height < minHeight)
            {
                if (topEdge) result.Y = result.Bottom - minHeight;
                else result.Height = minHeight;
            }
            return result;
        }

        /// <summary>普通窗口超过最大边界后进入覆盖任务栏的整屏，并保留拖动前的窗口位置。</summary>
        private void EnterFormFullscreen()
        {
            formRestoreBounds = Bounds;
            formMaximized = true;
            WindowState = FormWindowState.Normal;
            Bounds = Screen.FromControl(this).Bounds;
            SyncMaximizeButton();
        }

        private bool IsFormMaximized
        {
            get { return formMaximized || WindowState == FormWindowState.Maximized; }
        }

        /// <summary>
        /// 最大化/还原切换：无边框窗体按屏幕工作区最大化，避免遮住任务栏。
        /// </summary>
        private void ToggleMaximize()
        {
            if (IsFormMaximized)
            {
                RestoreFromMaximized();
            }
            else
            {
                MaximizeOnCurrentScreen();
            }
        }

        /// <summary>按当前屏幕工作区设置普通最大化，避免系统最大化在多屏负坐标下移出可见区域。</summary>
        private void MaximizeOnCurrentScreen()
        {
            Rectangle target = Screen.FromControl(this).WorkingArea;
            formRestoreBounds = WindowState == FormWindowState.Maximized ? RestoreBounds : Bounds;
            formMaximized = true;
            WindowState = FormWindowState.Normal;
            Bounds = target;
            SyncMaximizeButton();
        }

        /// <summary>还原普通最大化前的窗口位置。</summary>
        private void RestoreFromMaximized()
        {
            Rectangle target = formMaximized && !formRestoreBounds.IsEmpty ? formRestoreBounds : RestoreBounds;
            formMaximized = false;
            WindowState = FormWindowState.Normal;
            if (!target.IsEmpty) Bounds = target;
            SyncMaximizeButton();
        }

        private void SyncMaximizeButton()
        {
            if (maxBtn == null) return;
            IconKind kind = IsFormMaximized ? IconKind.Restore : IconKind.Maximize;
            if (maxBtn.Kind == kind) return;
            maxBtn.Kind = kind;
            maxBtn.AccessibleLabel = kind == IconKind.Restore ? "还原" : "最大化";
        }

        /// <summary>点「×」：按设置彻底退出或关闭时隐藏到系统托盘。</summary>
        private void OnCloseRequested()
        {
            if (config.CloseToTray)
            {
                HideToTray();
            }
            else
            {
                ExitApp();
            }
        }

        /// <summary>关闭兜底：用户关闭且配置为托盘时拦截为隐藏（如任务栏右键「关闭窗口」）。</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!exiting && _ready && tray != null && config.CloseToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();   // 导入在后台继续
                return;
            }
            if (e.CloseReason == CloseReason.UserClosing && SettingsWorkRunning())
            {
                e.Cancel = true;
                exiting = false;
                return;
            }
            // 用户关闭时桌面整理/还原仍在搬文件：拦下，等完成后再退出（关机无法等待，逐项保存已限制影响范围）。
            if (e.CloseReason == CloseReason.UserClosing && DesktopWorkRunning())
            {
                e.Cancel = true;
                exiting = false;
                MessageDialog.Show(this, "桌面整理或还原正在进行，完成后再退出，避免文件已移动却没有登记。", "退出",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // 先确认是否停止导入；真正退出时由队列收尾的 ExitApp 询问未保存的文本。
            if (importRunning && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                exiting = false;
                RequestImportExit();
                return;
            }
            // 任务栏「关闭窗口」、关机/注销等未经 ExitApp 的关闭：文本查看器有未保存修改时先询问；
            // 关机时选“取消”会阻止关机（系统会列出本程序），不再静默丢弃编辑内容。
            if (!exiting && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.WindowsShutDown)
                && ((textViewer != null && !textViewer.ConfirmLeave()) || !TryLeaveCollectionEdit()))
            {
                e.Cancel = true;
                return;
            }
            if (importRunning)
            {
                // 关机/结束任务无法等待：取消后放行，中断状态由下次启动的恢复流程处理。
                importCancel.Cancel();
            }
        }

        /// <summary>窗体真正关闭时释放托盘资源，避免残留图标。</summary>
        /// <summary>
        /// 窗体未经 Close 直接释放时 OnFormClosed 不会执行：在这里也注销消息过滤器，
        /// 否则已释放的窗体会一直留在过滤器链里，之后任何消息循环都会调用它的 PreFilterMessage。
        /// 重复注销无副作用。
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Application.RemoveMessageFilter(this);
                DisposeDatabaseMetadataRetryTimer();
                try { EndDragSession(); } catch (Exception ex) { Paths.LogError(ex); }
                // 直接 Dispose 不经过 OnFormClosed，必须在子控件销毁前撤销限时提示。
                if (!IsDisposed) importTip.Dispose();
                if (dragGhost != null)
                {
                    dragGhost.Dispose();
                    dragGhost = null;
                    dragGhostSession = null;
                    dragGhostApps = null;
                }
                // 托盘图标同理：只靠 OnFormClosed 移除时，未经 Close 释放的窗体会在进程退出后留下无主的托盘图标
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.Dispose();
                    tray = null;
                }
            }
            base.Dispose(disposing);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { EndDragSession(); } catch (Exception ex) { Paths.LogError(ex); }
            // 先收起播放器再走基类关闭：mpv 的视频输出挂在宿主窗口上，必须在窗口句柄销毁前终止；
            // 否则（尤其“关闭到托盘”时直接点×退出）终止发生在句柄销毁之后，能否顺利退出取决于 mpv 自身容错。
            try { if (videoPlayer != null && !videoPlayer.IsDisposed) HideVideoPlayer(); } catch (Exception ex) { Paths.LogError(ex); }
            SaveMusicState();   // 必须在停止播放之前：停止会清空列表和进度
            try { StopMusicPlayer(); } catch (Exception ex) { Paths.LogError(ex); }
            try { if (musicSession != null) musicSession.Dispose(); } catch (Exception ex) { Paths.LogError(ex); }
            try { if (localMusicScanCancel != null) localMusicScanCancel.Cancel(); } catch (Exception ex) { Paths.LogError(ex); }
            try { if (localMediaScanCancel != null) localMediaScanCancel.Cancel(); } catch (Exception ex) { Paths.LogError(ex); }
            if (importStatusTimer != null) importStatusTimer.Dispose();
            StopAutoScan();
            Application.RemoveMessageFilter(this);
            if (searchDebounce != null)
            {
                searchDebounce.Stop();
                searchDebounce.Dispose();
                searchDebounce = null;
            }
            if (iconFlushTimer != null)
            {
                iconFlushTimer.Stop();
                iconFlushTimer.Dispose();
                iconFlushTimer = null;
            }
            DisposeDatabaseMetadataRetryTimer();
            base.OnFormClosed(e);
            if (tray != null)
            {
                tray.Visible = false;
                tray.Dispose();
                tray = null;
            }
        }

        // ===== 滚轮路由：光标悬停侧栏时滚动分类列表，否则交默认处理（主内容区滚动）=====

        /// <summary>
        /// 系统把 WM_MOUSEWHEEL 发给焦点控件（通常是主内容区），导致光标悬停侧栏时无法滚动。
        /// 此过滤器先于派发按光标位置判定：命中侧栏则滚动侧栏并吞掉消息，否则放行。
        /// </summary>
        public bool PreFilterMessage(ref Message m)
        {
            // 已释放（或正在释放）的窗体不再处理任何消息：下面的判断会访问 Handle，对已释放窗体会抛 ObjectDisposedException
            if (IsDisposed || Disposing) return false;
            if (m.Msg == WM_LBUTTONDOWN && StartResizeFromChild(m.HWnd, Cursor.Position)) return true;
            // 子控件的原生滚动条位于非客户区，WM_NCHITTEST 和客户区鼠标消息都不会到主窗体；
            // 仅在滚动条覆盖的窗体边缘转交缩放，滚动条内侧仍由控件正常处理。
            if (m.Msg == WM_NCLBUTTONDOWN && m.HWnd != Handle
                && StartResizeFromChild(m.HWnd, ScreenPointFromLParam(m.LParam))) return true;
            // WM_SETCURSOR 直接发往子控件 WndProc，不经过消息泵，过滤器收不到；
            // 改用鼠标移动消息在边缘命中区设置缩放光标，按住按键拖动期间跳过以免覆盖拖放光标
            bool clientMove = m.Msg == WM_MOUSEMOVE;
            bool nonClientMove = m.Msg == WM_NCMOUSEMOVE && m.HWnd != Handle;
            if ((clientMove || nonClientMove) && (Control.MouseButtons == MouseButtons.None || resizingWindow))
                SetResizeCursorFromChild(m.HWnd, nonClientMove ? ScreenPointFromLParam(m.LParam) : Cursor.Position);
            if (m.Msg != WM_MOUSEWHEEL) return false;
            // 只路由发往主窗口的滚轮：模态对话框（属性、数据维护等）叠在侧栏上方时，滚轮属于对话框，不能被侧栏吞掉
            if (!IsMainWindowMessage(m.HWnd)) return false;
            // 全屏播放器覆盖侧栏，不能再用背后控件的矩形截获滚轮。
            if (playerFullscreen && videoPlayer.Visible)
            {
                if (m.HWnd == videoPlayer.Handle) return false;
                SendMessage(videoPlayer.Handle, m.Msg, m.WParam, m.LParam);
                return true;
            }
            long lp = m.LParam.ToInt64();
            Point screen = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            // 设置页打开时主内容区已隐藏：光标在设置页上则滚动设置页
            if (settingsOpen && settingsPage != null
                && settingsPage.RectangleToScreen(settingsPage.ClientRectangle).Contains(screen))
                return settingsPage.HandleWheel(delta);
            // 添加页打开时：光标在缩略图网格上由网格滚动，其余（原生列表）交给指针下的控件
            if (addPage != null && addPage.RectangleToScreen(addPage.ClientRectangle).Contains(screen))
                return addPage.HandleWheel(screen, delta);
            // 选封面页打开时：滚轮属于页面里指针下的控件，不能被它下面的侧栏吞掉
            if (coverPage != null && coverPage.RectangleToScreen(coverPage.ClientRectangle).Contains(screen))
                return false;
            bool sidebarVisible = sidebar != null && sidebar.Visible;
            bool colVisible = collectionSidebar != null && collectionSidebar.Visible;
            if (!sidebarVisible && !colVisible) return false;
            // 集合侧边栏优先：光标悬停其上时滚动集合列表
            if (colVisible && collectionSidebar.RectangleToScreen(collectionSidebar.ClientRectangle).Contains(screen))
            {
                collectionSidebar.ScrollByWheel(delta);
                return true;   // 已消费：避免主内容区同时滚动
            }
            // 光标悬停分类栏时滚动分类列表
            if (sidebarVisible && sidebar.RectangleToScreen(sidebar.ClientRectangle).Contains(screen))
            {
                sidebar.ScrollByWheel(delta);
                return true;
            }
            // 焦点在侧栏而光标在主内容区：系统把滚轮发给焦点控件（侧栏），侧栏不处理，
            // 这里转给光标下的控件，否则点击分类后主内容区就滚不动了
            if ((sidebarVisible && m.HWnd == sidebar.Handle) || (colVisible && m.HWnd == collectionSidebar.Handle))
            {
                Control under = GetChildAtPoint(PointToClient(screen));
                if (ReferenceEquals(under, headerStrip)) under = grid;   // 表头条只是盖在网格顶部，滚轮仍归网格
                if (under != null && under.IsHandleCreated && under.Handle != m.HWnd)
                {
                    SendMessage(under.Handle, m.Msg, m.WParam, m.LParam);
                    return true;
                }
            }
            return false;
        }

        private bool StartResizeFromChild(IntPtr source, Point screen)
        {
            if (!IsMainWindowMessage(source) || IsFormMaximized || playerFullscreen || WindowState != FormWindowState.Normal) return false;
            int hit = ResizeHitTest(PointToClient(screen));
            if (hit == 0) return false;
            ReleaseCapture();
            long packed = (long)(uint)(screen.X & 0xFFFF) | ((long)(uint)(screen.Y & 0xFFFF) << 16);
            resizingWindow = true;
            try
            {
                Cursor resizeCursor = ResizeCursor(hit);
                if (resizeCursor != null) Cursor.Current = resizeCursor;
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)hit, new IntPtr(packed));
            }
            finally
            {
                resizingWindow = false;
            }
            return true;
        }

        private bool SetResizeCursorFromChild(IntPtr source, Point screen)
        {
            if (!IsMainWindowMessage(source) || IsFormMaximized || playerFullscreen || WindowState != FormWindowState.Normal) return false;
            int hit = ResizeHitTest(PointToClient(screen));
            Cursor cursor = ResizeCursor(hit);
            if (cursor == null) return false;
            Cursor.Current = cursor;
            if (!resizeCursorPending)
            {
                resizeCursorPending = true;
                BeginInvoke((MethodInvoker)delegate
                {
                    resizeCursorPending = false;
                    if (IsDisposed || Disposing || (!resizingWindow && Control.MouseButtons != MouseButtons.None)) return;
                    Cursor deferred = ResizeCursor(ResizeHitTest(PointToClient(Cursor.Position)));
                    if (deferred != null) Cursor.Current = deferred;
                });
            }
            return true;
        }

        private bool IsMainWindowMessage(IntPtr source)
        {
            if (source == Handle) return true;
            for (Control control = Control.FromHandle(source); control != null; control = control.Parent)
                if (ReferenceEquals(control, this)) return true;
            return false;
        }

        /// <summary>键盘焦点是否在导航栏（分类栏或集合栏）上：点击分类/集合行后为 true。</summary>
        private bool RailHasFocus()
        {
            return (sidebar != null && sidebar.Focused) || (collectionSidebar != null && collectionSidebar.Focused);
        }

        private static Cursor ResizeCursor(int hit)
        {
            if (hit == HTLEFT || hit == HTRIGHT) return Cursors.SizeWE;
            if (hit == HTTOP || hit == HTBOTTOM) return Cursors.SizeNS;
            if (hit == HTTOPLEFT || hit == HTBOTTOMRIGHT) return Cursors.SizeNWSE;
            if (hit == HTTOPRIGHT || hit == HTBOTTOMLEFT) return Cursors.SizeNESW;
            return null;
        }

        /// <summary>构建常驻系统托盘图标；右键弹出 iOS 风格菜单（打开/设置/退出），双击图标恢复窗口。</summary>
        private void BuildTray()
        {
            tray = new NotifyIcon();
            tray.Text = "应用中心";
            Icon ico = ResolveAppIcon();
            if (ico != null) tray.Icon = ico;
            tray.Visible = true;
            tray.DoubleClick += delegate { ShowFromTray(); };
            tray.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right) ShowTrayMenu();
            };
        }

        /// <summary>托盘右键菜单：复用应用内 iOS 风格自绘菜单，自托盘图标向右、向上展开，越界时向屏幕内侧翻转。</summary>
        private void ShowTrayMenu()
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            items.Add(MkMenu("打开应用中心", delegate { ShowFromTray(); }));
            items.Add(MkMenu("设置", delegate { ShowFromTray(); OpenSettings(); }));
            items.Add(MkSep());
            items.Add(MkMenu("退出", delegate { ExitApp(); }));

            MenuWindow mw = new MenuWindow(items, 160);
            Point p = Cursor.Position;
            Rectangle wa = Screen.GetWorkingArea(p);
            int x = p.X + 8;                                         // 首选自托盘图标向右展开
            if (x + mw.Width > wa.Right - 8) x = p.X - 8 - mw.Width; // 右侧放不下翻到图标左侧
            if (x < wa.Left + 8) x = wa.Left + 8;
            int y = p.Y - mw.Height - 8;                             // 首选底边悬于光标上方，自图标向上展开
            if (y < wa.Top + 8) y = p.Y + 8;                         // 上方放不下翻到图标下方
            if (y + mw.Height > wa.Bottom - 8) y = wa.Bottom - 8 - mw.Height;
            mw.Location = new Point(x, y);
            // 托盘菜单锚定的是系统托盘而非应用窗口：置顶显示（与原生托盘菜单一致），避免被任务栏/前台窗口遮挡
            mw.TopMost = true;
            // 窗口隐藏到托盘时没有可归属的宿主，独立显示并置前
            if (Visible && WindowState != FormWindowState.Minimized) mw.Show(this);
            else { mw.Show(); mw.Activate(); }
        }

        /// <summary>
        /// 解析窗口/托盘图标：优先按 256px 从 exe 内嵌图标组取图（任务栏/高 DPI 下更清晰），
        /// 失败回退 32px 关联图标，再回退系统默认程序图标。
        /// </summary>
        private static Icon ResolveAppIcon()
        {
            try
            {
                IntPtr[] handles = new IntPtr[1];
                int[] ids = new int[1];
                uint count = PrivateExtractIcons(Application.ExecutablePath, 0, 256, 256, handles, ids, 1, 0);
                if (count > 0 && handles[0] != IntPtr.Zero) return Icon.FromHandle(handles[0]);
            }
            catch { }
            try
            {
                Icon ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null) return ico;
            }
            catch { }
            return SystemIcons.Application;
        }

        /// <summary>隐藏窗口到托盘（任务栏按钮随之消失），首次提示一次。</summary>
        private void HideToTray()
        {
            if (!_ready) { Hide(); return; }
            if (videoPlayer != null && !videoPlayer.IsDisposed) HideVideoPlayer();   // 窗体隐藏不触发子控件 VisibleChanged，先收起视频，避免托盘后台继续出声
            // 音乐会话独立于窗口句柄，托盘隐藏时继续播放；真正退出仍由 OnFormClosed 停止。
            if (WindowState != FormWindowState.Minimized) preTrayWindowState = WindowState;   // 记录最大化等状态
            Hide();
            if (!trayTipShown && tray != null)
            {
                trayTipShown = true;
                tray.ShowBalloonTip(3000, "应用中心", "已隐藏到托盘，双击图标可重新打开。", ToolTipIcon.Info);
            }
        }

        /// <summary>从托盘恢复窗口并置前。</summary>
        private void ShowFromTray()
        {
            Show();
            WindowState = preTrayWindowState == FormWindowState.Minimized ? FormWindowState.Normal : preTrayWindowState;
            if (_ready)
            {
                // 隐藏期间布局可能执行过；恢复后只校正可见性和几何，不重建集合上下文。
                SyncCollectionSidebarVisibility();
                LayoutControls();
                Invalidate();
            }
            Activate();
            BringToFront();
        }

        /// <summary>彻底退出：置标志后关闭窗体，由 OnFormClosed 释放托盘资源。</summary>
        private void ExitApp()
        {
            if (importRunning)
            {
                RequestImportExit();
                return;
            }
            if (SettingsWorkRunning()) return;
            if (DesktopWorkRunning())
            {
                MessageDialog.Show(this, "桌面整理或还原正在进行，完成后再退出，避免文件已移动却没有登记。", "退出",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (textViewer != null && !textViewer.ConfirmLeave()) return;
            if (!TryLeaveCollectionEdit()) return;
            exiting = true;
            if (tray != null) tray.Visible = false;
            Close();
        }

        /// <summary>设置页里的布局备份、恢复或撤销还在进行：提示并返回 true，调用方不退出。</summary>
        private bool SettingsWorkRunning()
        {
            if (settingsPage == null || !settingsPage.Busy) return false;
            MessageDialog.Show(this, "设置页里的备份、恢复或撤销正在进行，完成后再退出。", "退出",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        /// <summary>保存失败时优先使用数据库回填的新值；没能重新读取时撤回本次点击。</summary>
        private bool SaveSettingsSwitch(ref bool setting, bool value, [System.Runtime.CompilerServices.CallerMemberName] string action = "")
        {
            bool previous = setting;
            long revision = config.DatabaseRevision;
            setting = value;
            if (config.Save(action)) return true;
            if (config.DatabaseRevision == revision) setting = previous;
            BindSettingsPage();
            return false;
        }

        // ===== 窗体空白区（顶栏等）接受外部文件/文件夹拖入 =====

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            e.Effect = HandleExternalImport(null, null, e, false);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            e.Effect = HandleExternalImport(null, null, e, false);
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            e.Effect = HandleExternalImport(null, null, e, true);
        }

        protected override void OnDragLeave(EventArgs e)
        {
            HideImportTip();
            base.OnDragLeave(e);
        }

        private void BuildControls()
        {
            sidebar = new SidebarControl();
            sidebar.BackColor = Color.Transparent;   // 透出顶栏渐变与整体背景
            sidebar.SelectedChanged += OnSidebarSelect;
            sidebar.ExternalDrop = delegate(string category, DragEventArgs e, bool drop) { return HandleExternalImport(category ?? "", null, e, drop); };
            sidebar.ModeChanged += OnModeChanged;
            sidebar.CollapsedChanged += delegate { LayoutControls(); Invalidate(); };
            sidebar.AddCategoryRequested += OnAddCategory;
            sidebar.CategoryContextRequested += OnCategoryContext;
            sidebar.ReorderRequested += OnSidebarReorder;
            // 侧栏空白区可拖动窗体
            sidebar.MouseDown += delegate(object s, MouseEventArgs e)
            {
                // 最大化（铺满工作区的自定义最大化）与全屏时不能拖动，否则窗口被拖离却仍处于“最大化”状态
                if (e.Button == MouseButtons.Left && !IsFormMaximized && !playerFullscreen && sidebar.IsBlankArea(e.Location))
                {
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                }
            };
            Controls.Add(sidebar);

            grid = new AppGridControl();
            dragGhost = new DragGhostController(this);
            grid.LaunchRequested += delegate(AppInfo app)
            {
                if (currentCategory == "证件" && contentMode == SidebarControl.ContentMode.Website)
                {
                    List<AppInfo> selection = grid.SelectedApps;
                    if (selection.Count > 1 && selection.Contains(app) && TryOpenSelectedDocuments(selection, app, true)) return;
                }
                OnLaunch(app);
            };
            grid.TryOpenSelection = delegate(List<AppInfo> items) { return TryOpenSelectedDocuments(items, items[0], true); };
            grid.MenuRequested += OnContextMenu;
            grid.RenameRequested += RenameAddedEntry;
            grid.DeleteRequested += OnGridRowRemove;   // 集合内=移除（仅移出该集合）；分类/全部资源=删除
            grid.DeleteSelectionRequested += OnGridSelectionRemove;   // 键盘 Delete：一次处理全部选中项
            grid.CategoryTextProvider = GetCategoryText;
            grid.ReorderRequested += OnGridReorder;
            grid.DragMoved += OnGridDragMoved;
            grid.DragVisualStarted += OnGridDragVisualStarted;
            grid.DragVisualMoved += OnGridDragVisualMoved;
            grid.DragVisualExternalStarting += OnGridDragVisualExternalStarting;
            grid.DragVisualEnded += OnGridDragVisualEnded;
            grid.GiveFeedback += OnGridGiveFeedback;
            grid.QueryContinueDrag += OnGridQueryContinueDrag;
            grid.DroppedOutside += OnGridDroppedOutside;
            grid.ExternalDrop = delegate(DragEventArgs e, bool drop) { return HandleExternalImport(null, null, e, drop); };
            grid.DragOutData = ExportDragData;   // 拖出窗口：把条目实体文件交给资源管理器/其它程序
            grid.MoveIntoFolder += OnGridMoveIntoFolder;
            grid.CanMoveIntoFolder = CanMoveIntoFolder;
            grid.ResolveFolderDropIntent = ResolveFolderDropIntentForGrid;
            grid.BlankRightClicked += OnGridBlankRightClicked;
            grid.SortRequested += OnGridSortRequested;   // 列表表头点击排序（名称/大小/时间）
            grid.MetadataReady += OnGridMetadataReady;
            grid.SelectionChanged += OnGridSelectionChanged;
            Controls.Add(grid);

            // 列表栏位表头：盖在网格顶部的固定条（独立 HWND 不参与滚动），根治滚动时列名晃动/穿模
            headerStrip = new ListHeaderStrip(grid);
            Controls.Add(headerStrip);
            // 滚动条出现/消失会改变网格客户区宽度：表头条随之同步，保持与数据列对齐
            grid.ClientSizeChanged += delegate
            {
                if (headerStrip != null && headerStrip.Width != grid.ClientSize.Width) headerStrip.Width = grid.ClientSize.Width;
            };

            // 集合侧边栏：资源分类的第二级内嵌栏（全部 + 自定义集合 + 新建），单击选中/双击进入/右键编辑删除
            collectionSidebar = new CollectionSidebar();
            collectionSidebar.Visible = false;
            collectionSidebarShown = false;
            collectionSidebar.ItemSelected += OnCollectionSelected;
            collectionSidebar.ItemActivated += EnterCollection;
            collectionSidebar.ToggleRequested += OnCollectionToggleRequested;
            collectionSidebar.ContextRequested += ShowCollectionMenu;
            collectionSidebar.MoveFeedback = ResolveCollectionMoveFeedback;
            collectionSidebar.MoveRequested += MoveCollection;
            collectionSidebar.CreateRequested += delegate
            {
                string active = ActiveCollectionKey;
                if (!string.IsNullOrEmpty(active)) CreateCollectionUnder(active, null);
                else OnCreateCollection(null);
            };
            collectionSidebar.CollapsedChanged += delegate { LayoutControls(); Invalidate(); };
            collectionSidebar.ExternalDrop = delegate(string key, DragEventArgs e, bool drop)
            {
                ResourceCollection collection = FindCollectionByKey(key);
                return collection == null ? DragDropEffects.None : HandleExternalImport(collection.Parent, key, e, drop);
            };
            // 集合侧边栏空白区可拖动窗体（行/底部按钮/滚动条除外）
            collectionSidebar.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && !IsFormMaximized && !playerFullscreen && collectionSidebar.IsBlankArea(e.Location))
                {
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                }
            };
            Controls.Add(collectionSidebar);

            // 集合信息页：选中自定义集合后替换列表区域展示，点「进入」切换为集合内容
            collectionInfo = new CollectionInfoPanel();
            collectionInfo.EnterRequested += delegate { if (currentCollection != null) EnterCollection(currentCollection); };
            collectionInfo.EditRequested += OnCollectionEditRequested;    // 信息页点「编辑」：原地进入编辑页
            collectionInfo.EditSaveRequested += OnCollectionEditSave;     // 编辑页保存 / 创建（位置/名称/简介/封面）
            collectionInfo.EditCancelled += OnCollectionEditCancelled;    // 编辑页取消：恢复原来的内容
            collectionInfo.LocationPickRequested += OnCollectionPickLocation;   // 编辑页换位置
            collectionInfo.DraftValidator = ValidateCollectionEditDraft;  // 编辑页边输入边校验
            collectionInfo.CoverPickRequested += OnCollectionPickCover;   // 页内编辑更换封面
            collectionInfo.CoverAutoRequested += OnCollectionAutoCover;   // 页内编辑恢复自动封面
            Controls.Add(collectionInfo);

            // 图片查看器：默认隐藏，双击照片时替换列表区域（尺寸/位置与 grid 一致）
            imageViewer = new ImageViewerControl();
            imageViewer.CloseRequested += HideImageViewer;
            imageViewer.ResourceContextRequested += delegate(string path, Point screen)
                { ShowViewerResourceMenu(imageViewer, path, screen); };
            Controls.Add(imageViewer);

            textViewer = new TextViewerControl();
            textViewer.CloseRequested += HideTextViewer;
            textViewer.ResourceContextRequested += delegate(string path, Point screen)
                { ShowViewerResourceMenu(textViewer, path, screen); };
            Controls.Add(textViewer);

            archiveViewer = new ArchiveViewerControl();
            archiveViewer.CloseRequested += HideArchiveViewer;
            archiveViewer.ResourceContextRequested += delegate(string path, Point screen)
                { ShowViewerResourceMenu(archiveViewer, path, screen); };
            Controls.Add(archiveViewer);

            musicSession = new MusicPlaybackSession();
            musicSession.PlaybackStarting += delegate
            {
                // 打开视频之前发起的音乐播放（含自动切歌）不能在迟到时关掉新视频。
                if (musicSession.PlaybackRequestGeneration != videoMusicRequestGeneration) HideVideoPlayer();
            };

            // 视频播放器：默认隐藏，双击视频时替换列表区域（尺寸/位置与 grid 一致）
            videoPlayer = new VideoPlayerControl();
            videoPlayer.CloseRequested += OnVideoCloseRequested;     // 全屏时先退全屏再退播放器
            videoPlayer.FullscreenRequested += ToggleVideoFullscreen;
            videoPlayer.PlaybackStarting += delegate { PauseMusicForVideo(); };
            videoPlayer.ResourceContextRequested += delegate(string path, Point screen)
                { ShowViewerResourceMenu(videoPlayer, path, screen); };
            Controls.Add(videoPlayer);

            musicPlayer = new MusicPlayerControl();
            musicPlayer.AttachSession(musicSession);
            musicPlayer.CloseRequested += HideMusicPlayer;
            Controls.Add(musicPlayer);

            search = new SearchField();
            search.TabIndex = 1;
            search.AccessibleName = "搜索";
            // 输入防抖：连续按键期间不反复全量刷新（RefreshGrid 遍历全集较重），停顿 250ms 后刷新一次；
            // 清空搜索时立即刷新，保证 Esc/删空即时恢复全量列表
            searchDebounce = new System.Windows.Forms.Timer { Interval = 250 };
            searchDebounce.Tick += delegate { ApplySearch(); };
            search.TextChanged += delegate
            {
                if (restoringSearch) return;
                if (string.IsNullOrEmpty(search.Text)) ApplySearch();
                else
                {
                    searchDebounce.Stop();
                    searchDebounce.Start();
                }
            };
            Controls.Add(search);

            miniMusic = new MiniMusicPlayerControl();
            miniMusic.AttachSession(musicSession);
            miniMusic.CollectionRequested += ShowMiniMusicCollections;
            miniMusic.DefaultPlayRequested += PlayDefaultMiniMusic;
            miniMusic.ExpandRequested += ExpandMiniMusicPlayer;
            Controls.Add(miniMusic);

            countLabel = new SingleLineLabel();
            countLabel.AutoSize = false;
            countLabel.BackColor = Color.Transparent;
            countLabel.Font = Theme.CaptionFont;
            countLabel.ForeColor = Theme.TextSecondary;
            countLabel.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(countLabel);

            viewToggle = new ToggleSwitch();
            viewToggle.Checked = GetCategoryGridMode(currentCategory);
            viewToggle.AccessibleName = "网格视图";
            viewToggle.TabIndex = 2;
            viewToggle.CheckedChanged += delegate
            {
                if (restoringViewToggle) return;
                if (!SaveCategoryGridMode(currentCategory, viewToggle.Checked))
                {
                    RestoreViewToggle(GetCategoryGridMode(currentCategory));
                    return;
                }
                grid.GridMode = viewToggle.Checked;
                StartIconLoad();
                SyncHeaderStrip();
                UpdateToggleLabel();
            };
            Controls.Add(viewToggle);

            toggleLabel = new Label();
            toggleLabel.Text = "网格";
            toggleLabel.AutoSize = true;
            toggleLabel.BackColor = Color.Transparent;
            toggleLabel.Font = Theme.ButtonFont;
            toggleLabel.ForeColor = Theme.TextPrimary;
            toggleLabel.Cursor = Cursors.Hand;
            toggleLabel.TabStop = false;   // 开关本身已可聚焦，标签只作为可点击的补充
            toggleLabel.Click += delegate { viewToggle.Checked = !viewToggle.Checked; };
            Controls.Add(toggleLabel);

            organizeBtn = new RoundButton();
            organizeBtn.Text = "整理桌面";
            organizeBtn.Icon = UiIconKind.Organize;
            organizeBtn.Accent = false;
            organizeBtn.DropDown = true;   // 点了弹菜单：带下拉箭头
            organizeBtn.Size = new Size(112, 34);
            organizeBtn.AccessibleName = "整理桌面";
            organizeBtn.TabIndex = 4;
            organizeBtn.MouseDown += delegate { NoteMenuPress(organizeBtn); };
            organizeBtn.Click += OnOrganize;
            Controls.Add(organizeBtn);

            addBtn = new RoundButton();
            addBtn.Text = "添加";
            addBtn.Icon = UiIconKind.Add;
            addBtn.Accent = true;
            addBtn.Size = new Size(76, 34);
            addBtn.AccessibleName = "添加";
            addBtn.TabIndex = 3;
            addBtn.Visible = true;   // 常驻显示：可用与否用置灰表达，避免工具行宽度跳变
            addBtn.MouseDown += delegate { NoteMenuPress(addBtn); };
            addBtn.Click += OnAdd;
            Controls.Add(addBtn);

            // 标题行窗口按钮：无边框图标按钮，依次为 设置 / 最小化 / 最大化 / 关闭
            settingsBtn = new IconButton();
            settingsBtn.Kind = IconKind.Settings;
            settingsBtn.AccessibleLabel = "设置";
            settingsBtn.TabIndex = 5;
            settingsBtn.Click += delegate { OpenSettings(); };
            Controls.Add(settingsBtn);

            minBtn = new IconButton();
            minBtn.Kind = IconKind.Minimize;
            minBtn.AccessibleLabel = "最小化";
            minBtn.TabIndex = 6;
            minBtn.Click += delegate { WindowState = FormWindowState.Minimized; };
            Controls.Add(minBtn);

            maxBtn = new IconButton();
            SyncMaximizeButton();
            maxBtn.TabIndex = 7;
            maxBtn.Click += delegate { ToggleMaximize(); };
            Controls.Add(maxBtn);

            closeBtn = new IconButton();
            closeBtn.Kind = IconKind.Close;
            closeBtn.AccessibleLabel = "关闭";
            closeBtn.TabIndex = 8;
            closeBtn.Click += delegate { OnCloseRequested(); };
            Controls.Add(closeBtn);

            settingsPage = new SettingsPage();
            settingsPage.BackRequested += delegate { CloseSettings(); };
            settingsPage.ShowHiddenChanged += delegate
            {
                SaveSettingsSwitch(ref config.ShowHidden, settingsPage.ShowHidden);   // 返回主界面时统一刷新列表
            };

            settingsPage.AutoScanChanged += delegate
            {
                if (!SaveSettingsSwitch(ref config.AutoScan, settingsPage.AutoScan)) return;
                if (config.AutoScan) StartAutoScan();
                else StopAutoScan();
                desktopBackupPanel.Bind(config);
            };
            settingsPage.CloseToTrayChanged += delegate { SaveSettingsSwitch(ref config.CloseToTray, settingsPage.CloseToTray, "SetCloseToTray"); };
            settingsPage.StorageAddRequested += delegate { AddStoreLocationFromSettings(); };
            settingsPage.StorageEnabledRequested += delegate(int index, bool enabled)
            {
                List<ResourceStoreLocation> edited = ResourceStore.EditableLocations(config);
                if (index < 0 || index >= edited.Count) return;
                edited[index].Enabled = enabled;
                CommitStoreLocations(edited);
            };
            settingsPage.StorageMoveRequested += delegate(int index, int delta)
            {
                List<ResourceStoreLocation> edited = ResourceStore.EditableLocations(config);
                int other = index + delta;
                if (index < 0 || index >= edited.Count || other < 0 || other >= edited.Count) return;
                ResourceStoreLocation moved = edited[index];
                edited[index] = edited[other];
                edited[other] = moved;
                CommitStoreLocations(edited);
            };
            settingsPage.RescanRequested += delegate
            {
                // 「正在扫描」遮罩被设置页盖住，进度改由设置页的这一行显示
                settingsRescan = true;
                settingsPage.SetRescanState(SettingsPage.RescanState.Running);
                StartScan();
            };
            settingsPage.SelfTestRequested += delegate { RunSelfTestFromUi(); };
            // 布局备份、操作记录直接嵌在设置页右侧：恢复或撤销成功后重载配置，设置页保持打开
            layoutBackupPanel = new LayoutBackupPanel();
            layoutBackupPanel.Restored += delegate { ReloadAfterRestore(); };
            layoutBackupPanel.ExportRequested += ExportBackup;
            layoutBackupPanel.ImportRequested += ImportBackup;
            settingsPage.HostPanel(SettingsPage.SettingsSection.Backup, layoutBackupPanel);
            databasePanel = new DatabasePanel(config.Database);
            databasePanel.DataChanged += delegate { ReloadAfterRestore(); };
            settingsPage.HostPanel(SettingsPage.SettingsSection.Data, databasePanel);
            // 桌面收纳、导入记录原来是两个大弹窗，现在同样嵌在设置页右侧
            desktopBackupPanel = CreateDesktopBackupPanel();
            settingsPage.HostPanel(SettingsPage.SettingsSection.DesktopBackup, desktopBackupPanel);
            importHistoryPanel = CreateImportHistoryPanel();
            settingsPage.HostPanel(SettingsPage.SettingsSection.ImportHistory, importHistoryPanel);
            Controls.Add(settingsPage);
            settingsPage.Visible = false;   // 默认隐藏，仅点「设置」后显示

            loadingLabel = new Label();
            loadingLabel.AutoSize = false;
            loadingLabel.BackColor = Theme.Background;
            loadingLabel.Font = Theme.BodyFont;
            loadingLabel.ForeColor = Theme.TextSecondary;
            loadingLabel.TextAlign = ContentAlignment.MiddleCenter;
            loadingLabel.Text = "正在扫描应用…";
            loadingLabel.Visible = false;
            Controls.Add(loadingLabel);

            // 底部状态条（默认隐藏，搬运/处理时覆盖在内容区底部留白上）
            statusBar = new Panel();
            statusBar.BackColor = Theme.StatusBarBg;
            statusBar.Paint += delegate(object sender, PaintEventArgs e)
            {
                // 状态条覆盖父窗体底栏，上边线必须由它自己补画，否则出现时分界会消失。
                using (Pen line = new Pen(Theme.Separator, 1))
                    e.Graphics.DrawLine(line, Dpi(14), 0, Math.Max(Dpi(14), statusBar.Width - Dpi(14)), 0);
            };
            statusBar.Visible = false;
            Controls.Add(statusBar);
            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.BackColor = Color.Transparent;
            statusLabel.Font = Theme.BodyFont;
            statusLabel.ForeColor = Theme.TextPrimary;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusBar.Controls.Add(statusLabel);
            statusProgress = new IosProgressBar();
            statusBar.Controls.Add(statusProgress);
            statusDetail = new Label();
            statusDetail.AutoSize = false;
            statusDetail.BackColor = Color.Transparent;
            statusDetail.Font = Theme.CaptionFont;
            statusDetail.ForeColor = Theme.TextSecondary;
            statusDetail.TextAlign = ContentAlignment.MiddleLeft;
            statusBar.Controls.Add(statusDetail);

            grid.GridMode = GetCategoryGridMode(currentCategory);
            grid.BringToFront();
            headerStrip.BringToFront();
            SyncHeaderStrip();

            // 让无边框窗口可被拖动（顶栏/侧栏任意非交互区）
            MakeDraggable(this);
        }

        private void LayoutControls()
        {
            // 最小化时客户区为 0×0：此时排版会把全部控件压成空尺寸，还原时再整体撑开重绘，表现为窗口闪烁。
            // 还原必然改变窗体尺寸并触发 OnSizeChanged，届时按真实客户区补排。
            if (WindowState == FormWindowState.Minimized) return;
            // 子控件共享同一组几何尺寸，避免每个位置变化都让主窗体重新布局。
            SuspendLayout();
            try { LayoutContent(); }
            finally { ResumeLayout(true); }
        }

        private void LayoutContent()
        {
            int top = Dpi(Theme.TopBarHeight);
            int row1 = Dpi(Theme.TitleRowHeight);    // 行1：标题 + 窗口按钮
            int row2 = Dpi(Theme.ToolbarRowHeight);  // 行2：搜索和播放 + 视图切换 + 操作按钮
            int sb = Dpi(sidebar.CurrentWidth);
            int footerH = Dpi(ContentFooterH);

            sidebar.Location = new Point(0, 0);
            sidebar.Size = new Size(sb, ClientSize.Height);

            // 行1（标题行）：标题由 OnPaint 绘制；图标按钮贴右上角，等宽无间隔
            int rx = ClientSize.Width - Dpi(16);
            closeBtn.Location = new Point(rx - closeBtn.Width, (row1 - closeBtn.Height) / 2);
            maxBtn.Location = new Point(closeBtn.Left - maxBtn.Width, (row1 - maxBtn.Height) / 2);
            minBtn.Location = new Point(maxBtn.Left - minBtn.Width, (row1 - minBtn.Height) / 2);
            settingsBtn.Location = new Point(minBtn.Left - settingsBtn.Width, (row1 - settingsBtn.Height) / 2);
            SyncMaximizeButton();
            // 高缩放下工作区可能小于最小窗口。透明计数区也会拦截点击，右缘必须让开设置按钮。
            int countLeft = sb + Dpi(16 + 84);
            int countWidth = Math.Max(0, Math.Min(Dpi(240), settingsBtn.Left - Dpi(8) - countLeft));
            countLabel.SetBounds(countLeft, Dpi(8), countWidth, row1 - Dpi(16));
            countLabel.Visible = !settingsOpen && !OverlayPageOpen && countWidth > 0;

            // 行2（工具行）：搜索靠左；操作按钮自右缘向左排布，与行1右缘对齐
            int searchLeft = sb + Dpi(16);
            int fieldHeight = Dpi(34);
            int fieldTop = row1 + (row2 - fieldHeight) / 2;

            // 先更新切换文案，再依其实际宽度定位，避免文案切换后宽度变化导致错位
            UpdateToggleLabel();
            // 右侧分两组：「视图切换」（开关 + 文案）与「操作」（添加 / 整理桌面）。
            // 组内间距 8px、组间 16px，靠间距差表达分组，不额外画分隔线。
            organizeBtn.Location = new Point(rx - organizeBtn.Width, row1 + (row2 - organizeBtn.Height) / 2);
            addBtn.Location = new Point(organizeBtn.Left - addBtn.Width - Dpi(8), row1 + (row2 - addBtn.Height) / 2);
            int clusterLeft = addBtn.Visible ? addBtn.Left : organizeBtn.Left;
            toggleLabel.Location = new Point(clusterLeft - toggleLabel.PreferredWidth - Dpi(16), row1 + (row2 - toggleLabel.Height) / 2);
            viewToggle.Location = new Point(toggleLabel.Left - viewToggle.Width - Dpi(6), row1 + (row2 - viewToggle.Height) / 2);

            int contentWidth = Math.Max(0, ClientSize.Width - sb);
            int miniMin = Dpi(190);
            int miniRight = viewToggle.Left - Dpi(12);
            int room = Math.Max(0, miniRight - searchLeft);
            int withPlayer = room - Dpi(12) - miniMin;
            // 搜索框与播放器共用开关左边的空间。放不下两者时收起播放器，搜索框仍不能盖住开关。
            int searchWidth = Math.Max(Dpi(200), Math.Min(Dpi(480), contentWidth / 3));
            searchWidth = Math.Min(searchWidth, withPlayer >= Dpi(160) ? withPlayer : room);
            search.SetBounds(searchLeft, fieldTop, searchWidth, fieldHeight);
            search.Visible = !settingsOpen && !OverlayPageOpen && searchWidth >= Dpi(80);
            int miniLeft = search.Right + Dpi(12);
            int miniWidth = Math.Min(Dpi(960), Math.Max(0, miniRight - miniLeft));
            miniMusic.SetBounds(miniLeft, fieldTop, miniWidth, fieldHeight);
            bool miniFits = miniWidth >= miniMin;
            if (!miniFits) PauseMusicIfUnreachable();
            miniMusic.Visible = !settingsOpen && addPage == null && miniFits;

            int gridHeight = ClientSize.Height - top;
            // 集合侧边栏可见时占据主侧栏与内容区之间，网格与各查看器按该宽度让位
            int colW = 0;
            if (collectionSidebar != null)
            {
                colW = collectionSidebarShown ? Dpi(collectionSidebar.CurrentWidth) : 0;
                collectionSidebar.Location = new Point(sb, top);
                collectionSidebar.Size = new Size(colW, gridHeight);
            }
            // 主侧栏右缘的边界形态随集合栏显隐变化：集合栏可见时两栏相邻只画分隔线，否则直接邻接内容区
            sidebar.SubRailVisible = collectionSidebar != null && collectionSidebarShown;
            int contentX = sb + colW;
            int contentW = ClientSize.Width - contentX;
            // 列表/网格止于左右侧栏底部按钮栏之上，底部留白与两侧同高；查看器与信息页仍铺满内容区
            int gridH = Math.Max(0, gridHeight - Dpi(ContentFooterH));
            grid.Location = new Point(contentX, top);
            grid.Size = new Size(contentW, gridH);
            // 表头固定条贴网格顶部（覆盖网格顶部表头死区，不参与滚动）；宽度取网格客户区（不含竖向滚动条），
            // 与数据行、表头点击命中区同一宽度，也不会盖住滚动条顶部
            headerStrip.Location = grid.Location;
            headerStrip.Size = new Size(grid.ClientSize.Width, Dpi(AppGridControl.ListHeaderH));
            Point contentLoc = new Point(contentX, top);
            imageViewer.Location = contentLoc;
            imageViewer.Size = new Size(contentW, gridHeight);
            textViewer.Location = contentLoc;
            textViewer.Size = new Size(contentW, gridHeight);
            archiveViewer.Location = contentLoc;
            archiveViewer.Size = new Size(contentW, gridHeight);
            videoPlayer.Location = contentLoc;
            videoPlayer.Size = new Size(contentW, gridHeight);
            musicPlayer.Location = contentLoc;
            musicPlayer.Size = new Size(contentW, gridHeight);
            collectionInfo.Location = contentLoc;
            collectionInfo.Size = new Size(contentW, statusBar.Visible ? gridH : gridHeight);

            loadingLabel.Location = contentLoc;
            loadingLabel.Size = new Size(contentW, gridHeight);

            // 设置页：铺满标题行以下的全部区域（含侧栏与工具行），隐藏时位置保持有效
            settingsPage.Location = new Point(0, Dpi(Theme.TitleRowHeight));
            settingsPage.Size = new Size(ClientSize.Width, Math.Max(0, ClientSize.Height - Dpi(Theme.TitleRowHeight)));
            // 添加页与设置页同一区域；DPI 变化时尺寸可能不变，显式重排一次
            if (addPage != null)
            {
                addPage.Bounds = new Rectangle(0, Dpi(Theme.TitleRowHeight), ClientSize.Width, Math.Max(0, ClientSize.Height - Dpi(Theme.TitleRowHeight)));
                addPage.RefreshLayout();
            }
            LayoutCoverPage();

            // 底部状态条覆盖内容区留白，不压缩列表高度，也不推动原有底栏
            statusBar.Location = new Point(contentX, ClientSize.Height - footerH);
            statusBar.Size = new Size(contentW, footerH);
            statusLabel.Location = new Point(Dpi(12), 0);
            if (statusProgress.Visible)
            {
                statusLabel.Size = new Size(Dpi(160), footerH);
                statusProgress.Location = new Point(Dpi(176), (footerH - Dpi(18)) / 2);
                statusProgress.Size = new Size(Dpi(180), Dpi(18));
                statusDetail.Location = new Point(Dpi(366), 0);
                statusDetail.Size = new Size(Math.Max(0, statusBar.Width - Dpi(378)), footerH);
            }
            else
            {
                statusLabel.Size = new Size(Math.Max(0, statusBar.Width - Dpi(24)), footerH);
            }

            // 播放器全屏：视频区铺满客户区（置顶覆盖侧栏与顶栏），其余控件位置不动
            if (playerFullscreen && videoPlayer != null)
            {
                videoPlayer.Location = new Point(0, 0);
                videoPlayer.Size = ClientSize;
            }
            InvalidateContentFooter();   // 窗口宽度/侧栏显隐变化后重绘底部留白与集合文案
        }

        private void UpdateToggleLabel()
        {
            toggleLabel.Text = viewToggle.Checked ? "网格" : "列表";
        }

        /// <summary>按分类偏好同步开关外观；网格模式与图标加载由调用方随后统一应用。</summary>
        private void RestoreViewToggle(bool gridMode)
        {
            restoringViewToggle = true;
            try { viewToggle.Checked = gridMode; }
            finally { restoringViewToggle = false; }
            UpdateToggleLabel();   // 另一个会话已保存相同选择时，Checked 不变也要同步文案。
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (!_ready || DpiChangeInProgress) return;
            LayoutControls();
            UpdateRegion();
            grid.Invalidate();
        }

        protected override bool DeferDpiInitialization { get { return true; } }

        protected override void OnDpiScaleChanged()
        {
            base.OnDpiScaleChanged();
            if (!_ready) return;
            MinimumSize = new Size(Dpi(960), Dpi(560));
            LayoutControls();
            lock (iconQueued)
            {
                iconGen++;
                iconQueued.Clear();
                DisposeIcons(allApps);
                DisposeIcons(new List<AppInfo>(databaseRetained.Values));   // 数据库分页条目同样按新 DPI 尺寸重取图标
                ClearDatabaseSummaries(true);
            }
            if (grid != null) StartIconLoad();
            UpdateRegion();
            Invalidate(true);
        }

        private void UpdateRegion()
        {
            // 最大化/全屏时窗口与屏幕边缘贴合；Region 与 DWM 圆角都应取消，避免四角留缺口
            if (IsFormMaximized || playerFullscreen)
            {
                Region = null;
                return;
            }
            ApplyRoundedCorners(this);
        }

        /// <summary>
        /// 应用窗口圆角：Windows 11 交由 DWM 做系统圆角（边缘平滑无锯齿）；
        /// 旧系统回退到 Region 圆角（轻微锯齿，但保证圆角形状）。
        /// internal 供模态遮罩（ConfirmDialog.ShowModal）复用，保持遮罩与宿主同圆角。
        /// </summary>
        internal static void ApplyRoundedCorners(Form f)
        {
            try
            {
                if (IsWindows11OrGreater())
                {
                    int pref = DWMWCP_ROUND;
                    if (DwmSetWindowAttribute(f.Handle, DWMWA_WINDOW_CORNER_PREFERENCE,
                            ref pref, sizeof(int)) == 0)
                    {
                        systemCorners = true;
                        f.Region = null;
                        return;
                    }
                }
            }
            catch { }
            try
            {
                using (GraphicsPath path = Draw.RoundedPath(f.ClientRectangle,
                    DpiHelper.Scale(12, DpiHelper.ForControl(f))))
                    f.Region = new Region(path);
            }
            catch { }
        }

        // 系统已接管窗口圆角（Windows 11 DWM，半径 8）；否则窗口按半径 12 的区域裁剪
        private static bool systemCorners;

        /// <summary>
        /// 无边框窗口实际的圆角半径（已按 DPI 换算）。窗口自己画的底色、描边要用这个半径，
        /// 否则描边的圆角和窗口被裁出来的圆角对不上，四角会露出缝或被切掉一截。
        /// </summary>
        internal static int WindowCornerRadius(Control c)
        {
            return DpiHelper.Scale(systemCorners ? 8 : 12, DpiHelper.ForControl(c));
        }

        /// <summary>通过 RtlGetVersion 判断是否为 Windows 11（Build ≥ 22000）。</summary>
        private static bool IsWindows11OrGreater()
        {
            try
            {
                OSVERSIONINFOEX info = new OSVERSIONINFOEX();
                info.dwOSVersionInfoSize = Marshal.SizeOf(typeof(OSVERSIONINFOEX));
                if (RtlGetVersion(ref info) != 0) return false;
                return info.dwMajorVersion >= 10 && info.dwBuildNumber >= 22000;
            }
            catch { return false; }
        }

        // ===== 侧栏 =====

        private void RebuildSidebar()
        {
            List<SidebarControl.SidebarItem> list = new List<SidebarControl.SidebarItem>();
            if (contentMode == SidebarControl.ContentMode.Website)
            {
                // 资源模式：自定义资源分类在前、内置资源分类在后（与软件侧一致，以分隔线分组），底部「全部资源」
                // 两者均为资源条目投放目标
                for (int i = 0; i < config.ResourceCategories.Count; i++)
                {
                    string c = config.ResourceCategories[i];
                    list.Add(MkItem(c, c, true));
                }
                for (int i = 0; i < CategoryRules.ResourceBuiltIn.Length; i++)
                {
                    string c = CategoryRules.ResourceBuiltIn[i];
                    if (i == 0 && config.ResourceCategories.Count > 0) list.Add(Sep());
                    list.Add(MkItem(c, c, true));
                }
                list.Add(Sep());
                list.Add(MkItem("全部资源", "全部资源"));
            }
            else
            {
                list.Add(MkItem("常用", "常用"));
                // 「快捷中心」常驻显示（为空也在），并作为窗口内拖动条目的加入目标
                list.Add(MkItem(QuickCenter, QuickCenter, true));
                list.Add(Sep());
                // 中间区块（可拖动排序）：自定义分类在前、内置分类在后，中间以分隔线断开
                List<string> mid = OrderedMiddleCategories();
                int customCount = 0;
                for (int i = 0; i < mid.Count; i++)
                    if (config.CustomCategories.Contains(mid[i])) customCount++;
                for (int i = 0; i < mid.Count; i++)
                {
                    if (i == customCount && customCount > 0 && customCount < mid.Count)
                        list.Add(Sep());
                    // 中间区块均为可编辑分类：既是拖拽排序对象，也是窗口内拖动条目的加入目标
                    list.Add(MkItem(mid[i], mid[i], true, true, i < customCount ? 1 : 2));
                }
                list.Add(Sep());
                // 只读全集分类：全部软件（软件页面只收录软件；文件统一在资源模式「全部资源」查看）
                list.Add(MkItem("全部软件", "全部软件"));
            }
            sidebarItems = list;
            sidebar.SetItems(list);
            sidebar.SetActive(currentCategory);
            SyncAddButtonState();   // 启动与部分刷新路径不经过 OnSidebarSelect：按钮外观在这里跟上当前分类
        }

        /// <summary>
        /// 中间区块分类顺序：自定义分类在前、内置分类在后；两组分别按 config.SidebarOrder 记录排序，缺失项按各自默认顺序补齐。
        /// </summary>
        private List<string> OrderedMiddleCategories()
        {
            List<string> custom = new List<string>();
            for (int i = 0; i < config.CustomCategories.Count; i++)
                if (!custom.Contains(config.CustomCategories[i])) custom.Add(config.CustomCategories[i]);

            List<string> builtIn = new List<string>();
            for (int i = 0; i < CategoryRules.BuiltIn.Length; i++)
                if (!custom.Contains(CategoryRules.BuiltIn[i])) builtIn.Add(CategoryRules.BuiltIn[i]);

            List<string> result = new List<string>();
            AppendOrderedCategories(result, custom);
            AppendOrderedCategories(result, builtIn);
            return result;
        }

        private void AppendOrderedCategories(List<string> result, List<string> defaults)
        {
            for (int i = 0; i < config.SidebarOrder.Count; i++)
            {
                string name = config.SidebarOrder[i];
                if (defaults.Contains(name) && !result.Contains(name)) result.Add(name);
            }
            for (int i = 0; i < defaults.Count; i++)
                if (!result.Contains(defaults[i])) result.Add(defaults[i]);
        }

        /// <summary>侧栏分类拖动排序：把新的中间区块顺序写入 config.SidebarOrder 并重建（按分组换算，分隔线不影响结果）。</summary>
        private void OnSidebarReorder(int from, int to)
        {
            if (sidebarItems == null || from < 0 || from >= sidebarItems.Count || to < 0 || to >= sidebarItems.Count) return;
            if (!sidebarItems[from].Orderable || !sidebarItems[to].Orderable
                || sidebarItems[from].OrderGroup != sidebarItems[to].OrderGroup) return;

            // 源项所在分组在 items 中的起始下标（同组内条目在 items 中连续，组内不含分隔线）
            int group = sidebarItems[from].OrderGroup;
            int groupStart = from;
            while (groupStart - 1 >= 0 && sidebarItems[groupStart - 1].Orderable
                && sidebarItems[groupStart - 1].OrderGroup == group) groupStart--;
            int groupStartMid = CountOrderableBefore(groupStart);

            int fromMid = groupStartMid + (from - groupStart);
            int toMid = groupStartMid + (to - groupStart);

            List<string> order = OrderedMiddleCategories();
            if (fromMid < 0 || fromMid >= order.Count || fromMid == toMid) return;
            if (toMid < 0 || toMid >= order.Count) return;
            string moved = order[fromMid];
            order.RemoveAt(fromMid);
            order.Insert(toMid, moved);
            config.SidebarOrder = order;
            config.Save();
            RebuildSidebar();
        }

        /// <summary>统计 items 中下标 &lt; itemIndex 的可排序条目数量（即对应的 mid 下标）。</summary>
        private int CountOrderableBefore(int itemIndex)
        {
            int n = 0;
            for (int i = 0; i < itemIndex && i < sidebarItems.Count; i++)
                if (sidebarItems[i].Orderable) n++;
            return n;
        }

        private SidebarControl.SidebarItem MkItem(string text, string key)
        {
            return MkItem(text, key, false);
        }

        private SidebarControl.SidebarItem MkItem(string text, string key, bool dropTarget)
        {
            return MkItem(text, key, dropTarget, false);
        }

        private SidebarControl.SidebarItem MkItem(string text, string key, bool dropTarget, bool orderable)
        {
            return MkItem(text, key, dropTarget, orderable, 0);
        }

        private SidebarControl.SidebarItem MkItem(string text, string key, bool dropTarget, bool orderable, int orderGroup)
        {
            SidebarControl.SidebarItem it = new SidebarControl.SidebarItem();
            it.Text = text; it.Key = key; it.DropTarget = dropTarget;
            it.Orderable = orderable; it.OrderGroup = orderGroup;
            it.Icon = GetCategoryIcon(key);
            return it;
        }

        private string CategoryIconKey(string category)
        {
            return CategoryIcons.ConfigKey(contentMode == SidebarControl.ContentMode.Website, category);
        }

        private CategoryIconKind GetCategoryIcon(string category)
        {
            string iconName;
            if (config.CategoryIconNames.TryGetValue(CategoryIconKey(category), out iconName)
                || config.CategoryIconNames.TryGetValue(category, out iconName))
                return CategoryIcons.Parse(iconName, CategoryIcons.ForCategory(category));
            return CategoryIcons.ForCategory(category);
        }

        private void RemoveLegacyCategoryIconIfUnused(string category)
        {
            bool otherModeUsesCategory = contentMode == SidebarControl.ContentMode.Website
                ? config.CustomCategories.Contains(category)
                : config.ResourceCategories.Contains(category);
            if (!otherModeUsesCategory) config.CategoryIconNames.Remove(category);
        }
        private static SidebarControl.SidebarItem Sep()
        {
            SidebarControl.SidebarItem it = new SidebarControl.SidebarItem();
            it.Separator = true;
            return it;
        }

        private void OnSidebarSelect(string key)
        {
            if (!TryLeaveCollectionEdit()) return;
            currentCategory = key;
            currentCollection = null;   // 切换分类即退出集合，回到「全部」
            collectionEntered = true;   // 「全部」直接展示分类网格
            revealActiveCollection = false;
            sidebar.SetActive(key);
            // 每分类独立视图模式：切换分类时恢复该分类上次选择的网格/列表
            bool gm = GetCategoryGridMode(key);
            RestoreViewToggle(gm);   // 只恢复已记忆的偏好：不触发落盘（每次切换整库保存会清空条目路径缓存）
            grid.GridMode = gm;
            SyncHeaderStrip();
            addBtn.Visible = true;   // 常驻显示：按钮时有时无会让工具行与播放器宽度跟着跳变
            SyncAddButtonState();
            SyncCollectionSidebarVisibility();   // 集合侧边栏可见性先定，布局才能按宽度让位
            LayoutControls();
            RefreshGrid();
        }

        /// <summary>
        /// 内容模式切换（软件/资源）：重建侧栏分类并恢复各自上次选中的分类。
        /// 资源模式同样提供网格/列表开关，偏好按分类独立记忆。
        /// </summary>
        private void OnModeChanged(SidebarControl.ContentMode m)
        {
            if (!TryLeaveCollectionEdit()) return;
            contentMode = m;
            bool website = m == SidebarControl.ContentMode.Website;
            grid.ShowRowActions = website;
            grid.ShowTimeColumn = website;   // 资源列表额外显示日期列
            // 「添加」在资源模式弹菜单（带下拉箭头、宽一点），在软件模式直接进添加页
            addBtn.DropDown = website;
            addBtn.Width = Dpi(website ? 90 : 76);
            RebuildSidebar();
            if (website)
            {
                lastSoftwareCategory = currentCategory;
                OnSidebarSelect("照片");   // 默认聚焦单一分类，避免进入资源即加载全部条目
                return;
            }
            // 切回软件模式：恢复上次选中的软件分类，已不存在时回退「常用」
            bool exists = false;
            for (int i = 0; i < sidebarItems.Count; i++)
                if (!sidebarItems[i].Separator && sidebarItems[i].Key == lastSoftwareCategory) { exists = true; break; }
            OnSidebarSelect(exists ? lastSoftwareCategory : "常用");
        }

        /// <summary>
        /// 取指定分类的网格/列表偏好。已记录的按记忆值；
        /// 未记录时软件分类用全局 ViewGrid 兜底，资源分类默认列表（保持资源模式原有外观）。
        /// </summary>
        private bool GetCategoryGridMode(string cat)
        {
            bool v;
            if (config.CategoryViewMode.TryGetValue(cat, out v)) return v;
            return config.ViewGrid && contentMode != SidebarControl.ContentMode.Website;
        }

        /// <summary>保存失败时优先采用数据库重载的偏好；未能重载时还原原值（包括未设置）。</summary>
        private bool SaveCategoryGridMode(string cat, bool gridMode)
        {
            if (config.Database != null && !config.LoadFailed)
            {
                string warning;
                bool saved = config.Database.TrySaveViewMode(config, cat, gridMode, out warning);
                if (warning != null) RunOnUi(delegate {
                    MessageDialog.Show(this, warning, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
                return saved;
            }
            Dictionary<string, bool> modes = config.CategoryViewMode;
            bool previous;
            bool hadValue = modes.TryGetValue(cat, out previous);
            modes[cat] = gridMode;
            if (config.Save("BuildControls")) return true;   // 沿用原操作记录中的「修改设置」
            if (ReferenceEquals(modes, config.CategoryViewMode))
            {
                if (hadValue) modes[cat] = previous;
                else modes.Remove(cat);
            }
            if (config.LoadFailed) importTip.Show("配置读取失败，请重新启动应用后重试。", viewToggle, 0, viewToggle.Height, 3500);
            return false;
        }

        /// <summary>
        /// 「添加」按钮的可用外观与悬停提示：按钮常驻显示，只读/虚拟分类下置灰并说明原因，
        /// 点击时给出同样的提示（置灰的按钮仍可点击，否则用户无从得知为什么不能添加）。
        /// </summary>
        private void SyncAddButtonState()
        {
            bool editable = CanEditCategory(currentCategory);
            addBtn.Dimmed = !editable;
            importTip.SetToolTip(addBtn, editable ? adminAddTip : "当前分类不支持添加");
        }

        /// <summary>
        /// 允许添加/移除条目的分类：内置分类、自定义分类、资源分类与「快捷中心」；
        /// 常用与只读全集分类（全部软件/全部资源）不可编辑。
        /// </summary>
        private bool CanEditCategory(string cat)
        {
            if (IsReadOnlyCategory(cat) || cat == "常用") return false;
            if (cat == QuickCenter) return true;
            if (IsCustomCategory(cat)) return true;
            if (config.ResourceCategories.Contains(cat)) return true;
            for (int i = 0; i < CategoryRules.BuiltIn.Length; i++)
                if (CategoryRules.BuiltIn[i] == cat) return true;
            for (int i = 0; i < CategoryRules.ResourceBuiltIn.Length; i++)
                if (CategoryRules.ResourceBuiltIn[i] == cat) return true;
            return false;
        }

        /// <summary>只读全集分类：全部软件（软件模式）与全部资源（资源模式），不参与编辑与分类移动。</summary>
        private static bool IsReadOnlyCategory(string cat)
        {
            return cat == "全部软件" || cat == "全部资源";
        }

        /// <summary>当前网格排序的持久化作用域：集合内使用集合键，否则使用分类键。</summary>
        private string ReorderScopeKey()
        {
            return string.IsNullOrEmpty(currentCollection) ? currentCategory : currentCollection;
        }

        /// <summary>当前页面是否允许网格内拖动排序：集合键有效，或当前分类可排序。</summary>
        private bool CanReorderCurrentScope()
        {
            if (!string.IsNullOrEmpty(currentCollection))
                return CanShowCollectionSidebar && FindCollectionByKey(currentCollection) != null;
            return CanReorderCategory(currentCategory);
        }

        /// <summary>
        /// 允许网格内拖动排序的分类：可编辑分类 +「常用」。
        /// 「常用」不可增删条目，但用户可调整其展示顺序（与「拖出加入其它分类」相互独立）。
        /// </summary>
        private bool CanReorderCategory(string cat)
        {
            return CanEditCategory(cat) || cat == "常用";
        }

        /// <summary>可作为「拖出到其它分类加入」来源的分类：只读全集与「常用」；
        /// 其条目本身不可编辑，但支持多归属拖出（原归类与存储位置均不变）。</summary>
        private static bool IsDragOutSourceCategory(string cat)
        {
            return IsReadOnlyCategory(cat) || cat == "常用";
        }

        // ===== 扫描与图标 =====

        /// <summary>按设置启动自动监听：关掉「自动收录」或窗口已销毁时直接跳过。</summary>
        private void StartAutoScan()
        {
            StopAutoScan();
            if (config == null || !config.AutoScan || IsDisposed) return;
            autoScan = new AutoScanWatcher(this);
            autoScan.ChangesDetected += OnAutoScanDetected;
        }

        private void StopAutoScan()
        {
            if (autoScan == null) return;
            autoScan.ChangesDetected -= OnAutoScanDetected;
            autoScan.Dispose();
            autoScan = null;
        }

        /// <summary>
        /// 监听回调：先把桌面上新出现的快捷方式收进「快捷中心」（仅搬家模式），
        /// 再静默重扫，新装的软件随即出现在「全部软件」里。
        /// </summary>
        private void OnAutoScanDetected(object sender, EventArgs e)
        {
            if (config == null || !config.AutoScan || autoScan == null) return;
            List<string> fresh = autoScan.TakeNewDesktopFiles();
            if (fresh.Count > 0 && DesktopOrganizeOptions.AutoEnabled(config))
            {
                // 先登记「这些删除是我们自己造成的」，避免搬运后再白扫一遍
                autoScan.IgnoreDeletions(fresh);
                // 收纳要等桌面操作锁：整理/还原跨盘搬大文件夹时可能持锁数分钟，
                // 放在界面线程会把窗口卡死，所以在后台执行，完成后再静默重扫。
                AppConfig cfg = config;
                pendingAutoStash++;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string saveError = null;
                    AppConfig.BeginSaveBatch();
                    try
                    {
                        DesktopOrganizer.RunExclusive(delegate
                        {
                            int failed;
                            if (ReferenceEquals(config, cfg) && DesktopOrganizeOptions.AutoEnabled(cfg))
                                DesktopOrganizer.AutoStashShortcuts(cfg, fresh, out failed);
                        });
                    }
                    catch (Exception ex) { Paths.LogError(ex); }
                    finally { saveError = AppConfig.EndSaveBatch(); }
                    RunOnUi(delegate
                    {
                        pendingAutoStash--;
                        ReportBatchSaveFailure(cfg, saveError);
                        RefreshDesktopBackupPanel();
                        StartScan(false, true);
                    });
                });
                return;
            }
            StartScan(false, true);   // 静默重扫：保留打开中的图片/视频，不打断播放
        }

        private void StartScan()
        {
            StartScan(true, false);
        }

        /// <summary>执行扫描；showLoading=false 时不显示「正在扫描」遮罩（自动收录的静默重扫）。</summary>
        private void StartScan(bool showLoading)
        {
            StartScan(showLoading, false);
        }

        /// <summary>执行扫描；keepViewers=true 时列表原位刷新，不退出正在查看的图片/视频（静默重扫不打断播放）。</summary>
        private void StartScan(bool showLoading, bool keepViewers)
        {
            if (IsDisposed) return;
            if (showLoading)
            {
                loadingLabel.Visible = true;
                loadingLabel.BringToFront();
                // 设置页打开时扫描进度不应压住页面（从设置页「重新扫描」触发）
                if (settingsOpen) settingsPage.BringToFront();
                KeepOverlayPageOnTop();
            }
            // 扫描进行中再次请求：只登记一次补扫，避免多个扫描线程同时回写列表
            if (scanRunning)
            {
                scanPending = true;
                return;
            }
            scanRunning = true;
            // 后台线程不读界面线程会改写的配置集合：收藏/隐藏/分类覆盖回到界面线程后再套用，
            // 无数据库会话的收录列表在此先拷贝快照。
            Scanner worker = scanner;
            List<AddedEntry> addedSnapshot = config.Database == null ? new List<AddedEntry>(config.AddedItems) : null;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                List<AppInfo> result = null;
                try
                {
                    result = worker.ScanAll(false, addedSnapshot);
                }
                catch (Exception ex) { Paths.LogError(ex); }
                if (result != null)
                {
                    try { ScanCache.Save(result); } catch { }
                }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (IsDisposed || Disposing) { scanRunning = false; return; }
                        // 换列表与释放旧图标必须在 UI 线程完成，避免与绘制/图标加载竞态
                        scanRunning = false;
                        if (result != null)
                        {
                            scanner.ApplyConfig(result);
                            SwapApps(result);
                            RefreshGrid(keepViewers);
                            ScheduleDatabaseMetadata();
                        }
                        else countLabel.Text = "扫描失败，已保留当前列表";
                        if (scanPending)
                        {
                            scanPending = false;
                            StartScan(false, true);   // 扫描期间又来了一轮请求：补扫（同样不打断查看器）
                        }
                        else
                        {
                            loadingLabel.Visible = false;
                            if (settingsRescan)
                            {
                                settingsRescan = false;
                                settingsPage.SetRescanState(result != null
                                    ? SettingsPage.RescanState.Done : SettingsPage.RescanState.Failed);
                            }
                        }
                    });
                }
                catch { scanRunning = false; }
            });
        }

        /// <summary>
        /// 替换应用列表：自增图标代号使旧加载任务失效，并释放旧图标位图，防止 GDI 句柄累积。
        /// 仅在 UI 线程调用。
        /// </summary>
        private void SwapApps(List<AppInfo> newList)
        {
            lock (iconQueued)
            {
                iconGen++;
                iconQueued.Clear();
                DisposeIcons(allApps);   // 与后台图标赋值同锁，避免销毁后回写及位图泄漏
                ReleaseDatabaseRetained(shownApps);   // 重扫后图标来源可能变化：其余分类的保留图标下次按需重取
            }
            grid.ClearMetadataCache();
            allApps = newList ?? new List<AppInfo>();
        }

        private static void DisposeIcons(List<AppInfo> list)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                AppInfo a = list[i];
                if (a == null) continue;
                if (a.Icon != null)
                {
                    try { a.Icon.Dispose(); } catch { }
                    a.Icon = null;
                }
                if (a.SmallIcon != null)
                {
                    try { a.SmallIcon.Dispose(); } catch { }
                    a.SmallIcon = null;
                }
            }
        }

        private void StartIconLoad()
        {
            int gen = iconGen;
            bool loadGrid = grid.GridMode;
            int iconSize = Dpi(loadGrid ? Theme.IconSize : Theme.ListIconSize);
            List<AppInfo> pending = new List<AppInfo>();
            List<AppInfo> ordered = grid.GetAppsVisibleFirst();
            // 集合内容/搜索视图只显示部分成员，但集合侧栏其他封面仍需异步取得成员图标。
            if (contentMode == SidebarControl.ContentMode.Website && CanShowCollectionSidebar)
            {
                List<AppInfo> coverPool = VisibleResourcePool(currentCategory);
                HashSet<AppInfo> included = new HashSet<AppInfo>(ordered);
                for (int i = 0; i < coverPool.Count; i++)
                    if (included.Add(coverPool[i])) ordered.Add(coverPool[i]);
            }
            lock (iconQueued)
            {
                foreach (AppInfo app in ordered)
                {
                    Tuple<AppInfo, bool> request = Tuple.Create(app, loadGrid);
                    if (app == null || iconQueued.Contains(request)) continue;
                    if (loadGrid ? app.Icon != null : app.SmallIcon != null) continue;
                    iconQueued.Add(request);
                    pending.Add(app);
                }
            }
            if (pending.Count == 0) return;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (gen != iconGen) return; // 已被新一轮扫描取代，放弃
                    AppInfo a = pending[i];
                    bool changed = false;
                    if (loadGrid && a.Icon == null)
                    {
                        Bitmap bmp = null;
                        try { bmp = Icons.Extract(a, iconSize); }
                        catch { bmp = null; }
                        lock (iconQueued)
                        {
                            if (gen != iconGen) { if (bmp != null) bmp.Dispose(); return; }
                            if (a.Icon == null) { a.Icon = bmp; bmp = null; changed = true; }
                        }
                        if (bmp != null) bmp.Dispose();   // 并发现已填好时丢弃重复结果
                    }
                    if (!loadGrid && a.SmallIcon == null)
                    {
                        Bitmap sm = null;
                        try { sm = Icons.ExtractSmall(a, iconSize); }
                        catch { sm = null; }
                        lock (iconQueued)
                        {
                            if (gen != iconGen) { if (sm != null) sm.Dispose(); return; }
                            if (a.SmallIcon == null) { a.SmallIcon = sm; sm = null; changed = true; }
                        }
                        if (sm != null) sm.Dispose();
                    }
                    if (changed) RequestIconRefresh(a);   // 按条目登记局部刷新，不再每张图标整网格重绘
                }
                RequestIconRefresh();
            });
        }

        /// <summary>合并图标重绘请求：同一时刻至多挂起一次全量重绘，减少重复绘制。</summary>
        private void RequestIconRefresh()
        {
            if (Interlocked.CompareExchange(ref refreshPending, 1, 0) != 0) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    Interlocked.Exchange(ref refreshPending, 0);
                    if (IsDisposed || Disposing || grid == null || grid.IsDisposed) return;
                    grid.RefreshIcons();
                });
            }
            catch { Interlocked.Exchange(ref refreshPending, 0); }
        }

        /// <summary>
        /// 按条目的图标重绘：登记后由 80ms 定时器合并，逐条只失效该条目矩形，
        /// 避免初次加载每张图标都触发整网格重绘。
        /// </summary>
        private void RequestIconRefresh(AppInfo app)
        {
            if (app == null) { RequestIconRefresh(); return; }
            lock (iconDirty) { if (!iconDirty.Contains(app)) iconDirty.Add(app); }
            if (Interlocked.CompareExchange(ref refreshPending, 1, 0) != 0) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    Interlocked.Exchange(ref refreshPending, 0);
                    if (IsDisposed || Disposing || grid == null || grid.IsDisposed) return;
                    if (iconFlushTimer == null)
                    {
                        iconFlushTimer = new System.Windows.Forms.Timer { Interval = 80 };
                        iconFlushTimer.Tick += delegate { FlushIconRefresh(); };
                    }
                    iconFlushTimer.Stop();
                    iconFlushTimer.Start();
                });
            }
            catch { Interlocked.Exchange(ref refreshPending, 0); }
        }

        /// <summary>定时器触发：把登记的条目逐个局部失效（条目已不在列表时控件内部忽略）。</summary>
        private void FlushIconRefresh()
        {
            if (iconFlushTimer != null) iconFlushTimer.Stop();
            if (IsDisposed || Disposing || grid == null || grid.IsDisposed) return;
            List<AppInfo> batch;
            lock (iconDirty) { batch = new List<AppInfo>(iconDirty); iconDirty.Clear(); }
            bool coverIconReady = false;
            for (int i = 0; i < batch.Count; i++)
            {
                grid.InvalidateItem(batch[i]);
                if (coverIconWaiters.Contains(batch[i])) coverIconReady = true;
            }
            // 非图片集合封面复用已异步加载的文件图标：仅当到位的图标正是某个封面在等的，才重建当前集合 UI。
            if (coverIconReady && collectionSidebar != null && collectionSidebar.Visible) UpdateCollectionUi();
        }

        /// <summary>后台线程回 UI 的安全入口：窗口已销毁/句柄未创建时静默丢弃，避免关闭路径抛异常。</summary>
        private void RunOnUi(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (!IsDisposed && !Disposing) action();
                });
            }
            catch (ObjectDisposedException) { }       // 先捕获派生类
            catch (InvalidOperationException) { }     // ObjectDisposedException 的基类
        }

        // ===== 过滤与刷新 =====

        private void RefreshGrid()
        {
            RefreshGrid(false);
        }

        /// <summary>改词和清空共用可取消的离开确认。取消或保存失败时保留正文及原来的结果。</summary>
        private bool ApplySearch()
        {
            if (textViewer.ResolvingEdits || confirmingCollectionLeave)
            {
                searchDebounce.Start();
                return false;
            }
            searchDebounce.Stop();
            if (textViewer.Visible && !textViewer.ConfirmLeave())
            {
                RestoreAppliedSearch();
                return false;
            }
            if (SearchTextNow != appliedSearch && !TryLeaveCollectionEdit()) return false;
            RefreshGrid();
            return true;
        }

        private void RestoreAppliedSearch()
        {
            searchDebounce.Stop();   // 模态确认期间其他刷新可能重新启动了定时器。
            restoringSearch = true;
            try { search.Text = appliedSearch; }
            finally { restoringSearch = false; }
        }

        private bool FlushPendingSearch()
        {
            return !searchDebounce.Enabled || ApplySearch();
        }

        /// <summary>刷新列表；keepViewers=true 时保留打开中的图片/视频查看器（自动收录的静默重扫不打断播放）。</summary>
        private void RefreshGrid(bool keepViewers)
        {
            // 保存询问的模态消息循环仍在处理搜索计时器，等编辑会话完成后再刷新一次。
            if (!keepViewers && (confirmingCollectionLeave || (textViewer != null && textViewer.ResolvingEdits)))
            {
                searchDebounce.Start();
                return;
            }
            if (!keepViewers && SearchTextNow != appliedSearch && !TryLeaveCollectionEdit()) return;
            // 目录/过滤条件变化后，旧图标任务不再回写当前列表；与后台赋值同锁。
            lock (iconQueued) { iconGen++; iconQueued.Clear(); }
            cachedVisiblePool = null;   // 列表内容即将重建，资源池缓存同步失效
            if (!keepViewers)
            {
                // 切分类等主动刷新也会使用最新关键词，消费待执行的搜索，避免稍后重置选择。
                searchDebounce.Stop();
                // 列表内容即将变化（切分类/搜索/手动重扫），先退出图片/视频查看器，避免浏览序列过期
                HideImageViewer();
                HideTextViewer();
                HideArchiveViewer();
                HideVideoPlayer();
                HideMusicPlayer();
            }
            // 后台刷新不能提前应用尚未确认的关键词。
            if (!keepViewers || (!searchDebounce.Enabled && !textViewer.ResolvingEdits && !confirmingCollectionLeave)) appliedSearch = SearchTextNow;
            string kw = appliedSearch.Trim().ToLowerInvariant();
            List<AppInfo> shown = new List<AppInfo>();

            if (config.Database != null)
            {
                shown = ReadDatabasePage(kw);
            }
            else if (kw.Length > 0)
            {
                // 搜索跟随当前浏览层级：始终限定当前分类；集合内再限定当前文件夹的直接成员。
                if (!HasSearchCharacters(kw))
                {
                    categoryTotal = 0;
                }
                else
                {
                    foreach (AppInfo a in allApps)
                    {
                        if (!ShouldShow(a)) continue;
                        if (!MatchesContentMode(a)) continue;
                        if (!InCategory(a, currentCategory)) continue;
                        if (currentCollection != null && !IsInExtraCategory(a, currentCollection)) continue;
                        if (MatchesSearchFields(a, kw)) shown.Add(a);
                    }
                    categoryTotal = shown.Count;
                }
            }
            else if (contentMode == SidebarControl.ContentMode.Website)
            {
                // 资源模式：「全部资源」展示全部资源条目（资源分类下的本地文件/文件夹），其余分类按归属过滤；
                // 进入集合时仅显示集合成员（成员 = 属于父分类且额外归属该集合）
                List<AppInfo> catPool = new List<AppInfo>();   // 当前分类的可见资源池（供集合侧边栏/信息页复用）
                foreach (AppInfo a in allApps)
                {
                    if (!ShouldShow(a)) continue;
                    if (!IsResourceEntry(a)) continue;
                    if (!InCategory(a, currentCategory)) continue;
                    catPool.Add(a);
                    if (currentCollection != null && !IsInExtraCategory(a, currentCollection)) continue;
                    shown.Add(a);
                }
                cachedVisiblePool = catPool;
                categoryTotal = catPool.Count;
                if (kw.Length == 0 && CanReorderCurrentScope())
                    ApplyItemOrder(shown, ReorderScopeKey());
            }
            else
            {
                List<AppInfo> cat = new List<AppInfo>();
                foreach (AppInfo a in allApps)
                {
                    if (!ShouldShow(a)) continue;
                    if (InCategory(a, currentCategory)) cat.Add(a);
                }
                categoryTotal = cat.Count;
                shown.AddRange(cat);
                // 仅可排序分类（内置/自定义/快捷中心/常用，非搜索态）应用用户拖拽顺序
                if (kw.Length == 0 && CanReorderCurrentScope())
                    ApplyItemOrder(shown, ReorderScopeKey());
            }

            if (listSortColumn != null && config.Database == null) SortShown(shown, listSortColumn, listSortAsc);
            shownApps = shown;
            addedPrefetchPending = config.Database != null;   // 列表「所属」列等首次按路径查询时整页一次预读
            // 行内第二个按钮：集合视图（含集合内搜索）为「移除」，分类/全部资源下为「删除」
            grid.RowDeleteText = (contentMode == SidebarControl.ContentMode.Website
                && currentCollection != null) ? "移除" : "删除";
            UpdateGridEmptyState(kw);   // 列表为空时说清是哪种空（见 MainForm.EmptyState.cs）
            grid.SetApps(shown);
            StartIconLoad();
            // 拖动排序在可排序分类/集合、非搜索态开放；表头排序或分页内容不参与重排
            grid.AllowReorder = kw.Length == 0
                && CanReorderCurrentScope()
                && (config.Database == null || categoryTotal <= CurrentDatabasePageSize)
                && listSortColumn == null;   // 表头排序激活时禁用拖动排序，避免两套顺序语义冲突
            // 聚合页也接受拖入，由统一入口选择目标分类。
            grid.AllowExternalDrop = true;
            // 拖出来源：软件模式=搜索态或只读全集/「常用」；资源模式=搜索态、「全部资源」或可编辑资源分类
            // （后两者拖出用于「加入集合侧边栏/侧栏分类」，多归属）。与网格内排序相互独立。
            grid.AllowDragOut = contentMode == SidebarControl.ContentMode.Website
                ? (kw.Length > 0 || currentCategory == "全部资源" || CanEditCategory(currentCategory))
                : (kw.Length > 0 || IsDragOutSourceCategory(currentCategory));
            UpdateCount(shown.Count, categoryTotal);
            UpdateCollectionUi();   // 集合侧边栏/信息页随归属与可见性刷新
            SyncContentVisibility();
            InvalidateContentFooter();   // 集合名称/数量随内容刷新
        }

        /// <summary>内容区显隐：集合信息页/查看器/设置页优先，其余情况展示网格并置前。</summary>
        private void SyncContentVisibility()
        {
            if (settingsOpen || OverlayPageOpen) return;
            bool showGrid = !(collectionInfo != null && collectionInfo.Visible)
                && !imageViewer.Visible && !textViewer.Visible && !archiveViewer.Visible && !videoPlayer.Visible && !musicPlayer.Visible;
            if (showGrid)
            {
                if (!grid.Visible) grid.Visible = true;
                grid.BringToFront();
                headerStrip.BringToFront();
            }
            else if (grid.Visible)
            {
                grid.Visible = false;
            }
            SyncHeaderStrip();
            InvalidateContentFooter();   // 查看器/信息页切换后恢复底部集合文案
        }

        /// <summary>列表栏位表头显隐跟随网格：仅网格可见且为列表视图时显示（网格视图/查看器/设置页下隐藏）。</summary>
        private void SyncHeaderStrip()
        {
            headerStrip.Visible = grid.Visible && !grid.GridMode;
        }

        /// <summary>按拖拽排序记录重排：已记录的按序在前，未记录的保持原相对顺序排后。</summary>
        private void ApplyItemOrder(List<AppInfo> list, string category)
        {
            List<string> order;
            if (!config.ItemOrder.TryGetValue(category, out order) || order == null || order.Count == 0) return;
            Dictionary<string, int> rank = new Dictionary<string, int>();
            for (int i = 0; i < order.Count; i++)
                if (!rank.ContainsKey(order[i])) rank[order[i]] = i;

            List<AppInfo> known = new List<AppInfo>();
            List<AppInfo> unknown = new List<AppInfo>();
            for (int i = 0; i < list.Count; i++)
            {
                int r;
                // 旧版配置的排序键是「名称归一化 id」，导入时加 af: 前缀；按名称回退匹配
                if (list[i].Key != null && rank.TryGetValue(list[i].Key, out r)) known.Add(list[i]);
                else if (list[i].Name != null
                    && rank.TryGetValue("af:" + Scanner.NormalizeEntryName(list[i].Name), out r)) known.Add(list[i]);
                else unknown.Add(list[i]);
            }
            known.Sort(delegate(AppInfo x, AppInfo y)
            {
                int rx = RankOf(rank, x);
                int ry = RankOf(rank, y);
                return rx.CompareTo(ry);
            });
            list.Clear();
            list.AddRange(known);
            list.AddRange(unknown);
        }

        /// <summary>排序名次：优先精确 Key，其次按名称归一化回退（兼容旧版导入的 af: 键）。</summary>
        private static int RankOf(Dictionary<string, int> rank, AppInfo a)
        {
            int r;
            if (a.Key != null && rank.TryGetValue(a.Key, out r)) return r;
            if (a.Name != null && rank.TryGetValue("af:" + Scanner.NormalizeEntryName(a.Name), out r)) return r;
            return int.MaxValue;
        }

        /// <summary>条目拖动排序完成：调整当前展示顺序并写入 config.ItemOrder 后刷新。</summary>
        private void OnGridReorder(int from, int to)
        {
            if (from < 0 || from >= shownApps.Count) return;
            if (to < 0 || to >= shownApps.Count) return;
            if (from == to) return;
            AppInfo moved = shownApps[from];
            shownApps.RemoveAt(from);
            shownApps.Insert(to, moved);

            List<string> order = new List<string>();
            for (int i = 0; i < shownApps.Count; i++) order.Add(shownApps[i].Key ?? string.Empty);
            config.ItemOrder[ReorderScopeKey()] = order;
            config.Save();
            RefreshGrid();
        }

        /// <summary>网格拖动条目期间：优先联动集合侧边栏高亮，其次侧栏可投放分类。</summary>
        private void OnGridDragMoved(Point screen)
        {
            string colKey = collectionSidebar != null && collectionSidebar.Visible
                ? collectionSidebar.DropCollectionAtScreen(screen) : null;
            string catKey = colKey == null && sidebar != null ? sidebar.DropCategoryAtScreen(screen) : null;
            List<AppInfo> sourceApps = dragGhostApps ?? (grid == null ? null : grid.SelectedApps);
            if (!string.Equals(colKey, dragCollectionTarget, StringComparison.Ordinal))
            {
                dragCollectionTarget = colKey;
                dragCollectionIntent = ResolveAddIntent(sourceApps, colKey);
            }
            if (!string.Equals(catKey, dragCategoryTarget, StringComparison.Ordinal))
            {
                dragCategoryTarget = catKey;
                dragCategoryIntent = ResolveAddIntent(sourceApps, catKey);
            }
            if (collectionSidebar != null) collectionSidebar.SetExternalDropHighlight(colKey);
            if (sidebar != null) sidebar.SetExternalDropHighlight(catKey);
        }

        /// <summary>拖动越过阈值：立即克隆图标快照，后续动画不依赖 AppInfo 中的可替换位图。</summary>
        private void OnGridDragVisualStarted(List<AppInfo> apps, bool useSmallIcon, Point screen)
        {
            EndDragSession();   // 上一次会话若因异常未清理，先清空再开新会话
            dragGhostApps = apps;
            dragGhostSession = dragGhost != null
                ? dragGhost.Begin(apps, useSmallIcon, screen)
                : null;
        }

        /// <summary>内部拖动：移动拖影，并把网格状态与侧栏/集合真实命中合并为三态反馈。</summary>
        private void OnGridDragVisualMoved(Point screen, DragDropIntent gridIntent)
        {
            if (dragGhost == null || dragGhostSession == null) return;
            dragGhost.Move(dragGhostSession, screen);
            dragGhost.SetState(dragGhostSession, ResolveInternalDragIntent(screen, gridIntent));
        }

        private DragDropIntent ResolveInternalDragIntent(Point screen, DragDropIntent gridIntent)
        {
            if (!string.IsNullOrEmpty(dragCollectionTarget)) return dragCollectionIntent;
            if (!string.IsNullOrEmpty(dragCategoryTarget)) return dragCategoryIntent;

            Point client = PointToClient(screen);
            if (!ClientRectangle.Contains(client)) return DragDropIntent.Neutral;
            if (collectionSidebar != null && collectionSidebar.Visible
                && collectionSidebar.Bounds.Contains(client)) return DragDropIntent.Reject;
            if (sidebar != null && sidebar.Bounds.Contains(client)) return DragDropIntent.Reject;
            if (grid != null && grid.Bounds.Contains(client)) return gridIntent;
            return DragDropIntent.Reject;
        }

        /// <summary>
        /// 分类/集合的三态预检：与实际 AddItemsToCategory 使用同一套归属与类型规则。
        /// Accept 只表示“这里有动作”，真正落盘仍可能因保存失败而回滚。
        /// </summary>
        private DragDropIntent ResolveAddIntent(List<AppInfo> apps, string category)
        {
            if (apps == null || apps.Count == 0 || string.IsNullOrEmpty(category))
                return DragDropIntent.Neutral;

            bool isCollection = CollectionKeys.IsCollectionKey(category);
            ResourceCollection col = null;
            if (isCollection)
            {
                col = FindCollectionByKey(category);
                if (col == null) return DragDropIntent.Reject;
            }
            else if (!CanEditCategory(category))
            {
                return DragDropIntent.Reject;
            }

            int eligible = 0, already = 0;
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo app = apps[i];
                if (app == null || string.IsNullOrEmpty(app.Key)) continue;
                if (isCollection && !CanJoinResourceCategory(app, col.Parent)) continue;
                if (InCategory(app, category)) { already++; continue; }
                if (!isCollection && !FitsTargetCategory(app, category)) continue;
                eligible++;
            }
            if (eligible > 0) return DragDropIntent.Accept;
            return already > 0 ? DragDropIntent.Neutral : DragDropIntent.Reject;
        }

        /// <summary>OLE 接管：保留当前拖影会话，后续位置和效果改由 GiveFeedback 驱动。</summary>
        private void OnGridDragVisualExternalStarting(Point screen, int payloadCount)
        {
            dragGhostExternal = true;   // 视觉创建失败也必须让 OLE Esc 走系统取消，再由 finally 清理
            if (dragGhost == null || dragGhostSession == null) return;
            dragGhost.EnterExternal(dragGhostSession);
            if (payloadCount > 0) dragGhost.SetPayloadCount(dragGhostSession, payloadCount);
            dragGhost.Move(dragGhostSession, screen);
        }

        private void OnGridGiveFeedback(object sender, GiveFeedbackEventArgs e)
        {
            if (!dragGhostExternal || dragGhost == null || dragGhostSession == null) return;
            Point screen = Cursor.Position;
            dragGhost.Move(dragGhostSession, screen);
            dragGhost.SetState(dragGhostSession,
                e.Effect == DragDropEffects.None ? DragDropIntent.Reject : DragDropIntent.Accept);
        }

        private void OnGridQueryContinueDrag(object sender, QueryContinueDragEventArgs e)
        {
            // Esc 只请求系统取消；拖影由 DoDragDrop 返回后的 finally 统一结束，避免提前结束。
            if (dragGhostExternal && e.EscapePressed) e.Action = DragAction.Cancel;
        }

        private void OnGridDragVisualEnded()
        {
            EndDragSession();
        }

        /// <summary>统一清理入口：拖影、两个侧栏高亮和会话快照一次清空，可重复调用。</summary>
        private void EndDragSession()
        {
            dragGhostExternal = false;
            dragGhostApps = null;
            dragCollectionTarget = null;
            dragCategoryTarget = null;
            dragCollectionIntent = DragDropIntent.Neutral;
            dragCategoryIntent = DragDropIntent.Neutral;
            if (collectionSidebar != null) collectionSidebar.SetExternalDropHighlight(null);
            if (sidebar != null) sidebar.SetExternalDropHighlight(null);
            if (dragGhost != null) dragGhost.End(dragGhostSession);
            dragGhostSession = null;
        }

        /// <summary>系统取消/最小化：先让网格清掉内部状态，再统一清理视觉与侧栏高亮。</summary>
        private void CancelGridDragSession()
        {
            // OLE 接管后取消与结束由 DoDragDrop 的返回路径负责；提前结束会绕过 finally 的统一清理。
            if (dragGhostExternal) return;
            if (grid != null && !grid.IsDisposed) grid.CancelActiveDrag();
            EndDragSession();
        }

        /// <summary>网格外松手：命中集合行则整批「加入集合」；否则落侧栏分类按原逻辑「加入」。</summary>
        private void OnGridDroppedOutside(List<AppInfo> apps, Point screen)
        {
            try
            {
                if (apps == null || apps.Count == 0) return;
                string colKey = collectionSidebar != null && collectionSidebar.Visible
                    ? collectionSidebar.DropCollectionAtScreen(screen) : null;
                if (colKey != null)
                {
                    AddItemsToCategory(apps, colKey);
                    return;
                }
                string cat = sidebar != null ? sidebar.DropCategoryAtScreen(screen) : null;
                if (string.IsNullOrEmpty(cat)) return;
                AddItemsToCategory(apps, cat);
            }
            finally
            {
                EndDragSession();   // 空列表、无效目标和异常路径同样清理高亮，绝不执行额外投放
            }
        }

        /// <summary>
        /// 可被移动/删除/剪切的条目：必须是本应用存储目录内的文件或文件夹，且不是 exe/快捷方式等启动文件。
        /// 只登记引用的用户原位置文件不在范围内，避免误删或搬走来源。
        /// </summary>
        private bool IsManagedMutableEntry(AppInfo app)
        {
            if (app == null || !app.IsFile || string.IsNullOrEmpty(app.TargetPath)) return false;
            string path = app.TargetPath;
            if (Scanner.IsUrl(path) || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return false;
            bool folder = Directory.Exists(path);
            if (!folder && IsLauncherFile(path)) return false;
            return IsManagedPath(path);
        }

        /// <summary>
        /// 可拖入目录条目的来源：本应用管理的文件/文件夹（收录与收纳库条目，Key 为 add:路径）。
        /// 桌面/开始菜单快捷方式条目（lnk:/af:）的目标是用户自己的文件，不能被搬走。
        /// </summary>
        private bool CanMoveIntoFolder(AppInfo app)
        {
            return app != null && !string.IsNullOrEmpty(app.Key)
                && app.Key.StartsWith("add:", StringComparison.OrdinalIgnoreCase)
                && IsManagedMutableEntry(app);
        }

        private sealed class FolderMovePlan
        {
            public string Source;
            public string TargetDir;
            public bool IsDirectory;
            public string DisplayName;
        }

        /// <summary>网格拖影使用的目录落点预检；不接受时不会在实际松手阶段再偷偷改走排序。</summary>
        private DragDropIntent ResolveFolderDropIntentForGrid(AppInfo source, AppInfo folder)
        {
            FolderMovePlan plan;
            return CheckFolderMove(source, folder, false, out plan);
        }

        /// <summary>目录搬迁的唯一校验入口：预检与实际搬迁共享，避免拖影显示 Accept 后落点行为不一致。</summary>
        private DragDropIntent CheckFolderMove(AppInfo src, AppInfo folder, bool showHint, out FolderMovePlan plan)
        {
            plan = null;
            if (moveIntoFolderRunning || src == null || folder == null
                || !CanMoveIntoFolder(src) || !folder.IsFolder) return DragDropIntent.Reject;

            string sp = src.TargetPath;
            string dp = folder.TargetPath;
            if (string.IsNullOrEmpty(sp) || string.IsNullOrEmpty(dp)) return DragDropIntent.Reject;
            if (!Directory.Exists(dp)) return DragDropIntent.Reject;
            bool srcIsDir = Directory.Exists(sp);
            if (!srcIsDir && !File.Exists(sp)) return DragDropIntent.Reject;
            if (IsUnder(sp, dp)) return DragDropIntent.Reject;

            try
            {
                string fullSource = Path.GetFullPath(sp).TrimEnd('\\', '/');
                string fullTarget = Path.GetFullPath(dp).TrimEnd('\\', '/');
                string parent = Path.GetDirectoryName(fullSource);
                if (parent != null && string.Equals(parent.TrimEnd('\\', '/'), fullTarget,
                    StringComparison.OrdinalIgnoreCase)) return DragDropIntent.Neutral;
            }
            catch { return DragDropIntent.Reject; }

            if (srcIsDir && config.AddedItems.EntriesUnder(sp).Count > 0)
            {
                if (showHint)
                    MessageDialog.Show(this, "「" + src.DisplayName() + "」内包含其它已收录的项目，移动后这些项目会失效。\n请先移除这些项目后再移动。",
                        "移动", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return DragDropIntent.Reject;
            }

            plan = new FolderMovePlan {
                Source = sp, TargetDir = dp, IsDirectory = srcIsDir, DisplayName = src.DisplayName()
            };
            return DragDropIntent.Accept;
        }

        /// <summary>
        /// 文件类型条目拖入目录类型条目：把条目目标（文件/文件夹）搬迁进该目录，
        /// 并同步自建条目的持久化记录与归属配置（Key 由路径派生，需迁移）。
        /// 已直接位于目标内 / 拖入自身子目录 / 搬运失败时不做任何变更（同资源管理器）。
        /// </summary>
        private void OnGridMoveIntoFolder(AppInfo src, AppInfo folder)
        {
            FolderMovePlan plan;
            if (CheckFolderMove(src, folder, true, out plan) != DragDropIntent.Accept) return;
            string sp = plan.Source;
            string dp = plan.TargetDir;
            bool srcIsDir = plan.IsDirectory;
            // 文件夹内还有其它收录项时，移动会让它们全部指向旧路径而失效
            if (srcIsDir && config.AddedItems.EntriesUnder(sp).Count > 0)
            {
                MessageDialog.Show(this, "「" + src.DisplayName() + "」内包含其它已收录的项目，移动后这些项目会失效。\n请先移除这些项目后再移动。",
                    "移动", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string dest = UniqueEntryDest(dp, Path.GetFileName(sp.TrimEnd('\\', '/')));
            string displayName = plan.DisplayName;
            string oldKey = src.Key;
            moveIntoFolderRunning = true;
            grid.Enabled = false;
            ShowStatusBar("正在移动「" + displayName + "」…", 0, 0);
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool sourceRemoved = false;
                Exception failure = null;
                try
                {
                    sourceRemoved = srcIsDir
                        ? DesktopOrganizer.MoveDirectory(sp, dest)   // 同卷 Move / 跨卷 复制+校验删源
                        : DesktopOrganizer.MoveFile(sp, dest);
                }
                catch (Exception ex) { failure = ex; Paths.LogError(ex); }

                RunOnUi(delegate
                {
                    moveIntoFolderRunning = false;
                    grid.Enabled = true;
                    HideStatusBar();
                    if (failure != null)
                    {
                        MessageDialog.Show(this, "无法移动「" + displayName + "」，原文件保持不变。\n" + failure.Message, "移动",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    // 应用内移动让旧路径消失，不是“移出”：撤掉旧路径的移出检测，剪切中的同一项也随之作废，
                    // 避免之后粘贴去搬一个已不在原处（或只剩残留）的路径。
                    ForgetMoveOutAfterRename(sp);
                    // 持久化留在 UI 线程：RekeyEntry 会同步更新当前列表依赖的收藏、集合和排序键。
                    RekeyEntry(oldKey, "add:" + dest, sp, dest, srcIsDir);
                    if (!config.Save("physical.files.move"))
                    {
                        InvalidateAddedIndex();
                        string rollbackError = null;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            try { RollbackFolderMove(sp, dest, srcIsDir, sourceRemoved); }
                            catch (Exception ex) { rollbackError = ex.Message; Paths.LogError(ex); }
                            RunOnUi(delegate
                            {
                                StartScan(false);
                                if (rollbackError == null)
                                    MessageDialog.Show(this, "资源库未能保存，已把「" + displayName + "」恢复到原位置。\n" + config.DatabaseError,
                                        "移动", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                else
                                    MessageDialog.Show(this, "资源库未能保存，且文件回滚失败。\n原位置：" + sp + "\n目标位置：" + dest + "\n" + rollbackError,
                                        "移动", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            });
                        });
                        return;
                    }
                    StartScan(false);
                    if (!sourceRemoved)
                        MessageDialog.Show(this, "已移动到「" + dp + "」，但原位置有内容未能删除（可能正被使用，或在移动期间被修改），已保留在：\n" + sp,
                            "移动", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
            });
        }

        private static void RollbackFolderMove(string source, string dest, bool isDir, bool sourceRemoved)
        {
            bool destExists = isDir ? Directory.Exists(dest) : File.Exists(dest);
            bool sourceExists = isDir ? Directory.Exists(source) : File.Exists(source);
            if (!destExists) return;
            if (!sourceRemoved && sourceExists)
            {
                // 跨卷复制已落地但源文件仍保留：只清理本次新增的副本。
                if (isDir) Directory.Delete(dest, true); else File.Delete(dest);
                return;
            }
            if (sourceExists) throw new IOException("原位置在移动期间出现了同名文件，无法自动回滚。");
            if (isDir) DesktopOrganizer.MoveDirectory(dest, source);
            else DesktopOrganizer.MoveFile(dest, source);
        }

        /// <summary>目标目录下的可用名称：避开磁盘上已有的文件，也避开曾收录过的路径（避免继承旧条目的隐藏/分类等设置）。</summary>
        private string UniqueEntryDest(string dir, string name)
        {
            string dest = Path.Combine(dir, name);
            int i = 1;
            while (File.Exists(dest) || Directory.Exists(dest) || config.AddedItems.ByPath(dest).Count > 0)
                dest = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + "_" + i++ + Path.GetExtension(name));
            return dest;
        }

        /// <summary>
        /// 网格空白处右键（仅资源页面）：集合内只提供一个「新建子集合」入口；
        /// 集合外保留磁盘文件夹、文本文档和一级集合入口。
        /// </summary>
        private void OnGridBlankRightClicked(Point screen)
        {
            if (contentMode != SidebarControl.ContentMode.Website) return;
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            MenuWindow.MenuItem paste = MkMenu("粘贴文件  Ctrl+V", delegate { grid.Focus(); PasteImportFiles(); });
            paste.Disabled = !CanImportHere || !ClipboardHasFiles();
            items.Add(paste);
            items.Add(MkMenu("导入记录…", ShowImportHistory));
            if (CanEditCategory(currentCategory))
            {
                items.Add(MkSep());
                string activeCollection = ActiveCollectionKey;
                if (!string.IsNullOrEmpty(activeCollection))
                {
                    items.Add(MkMenu("新建子集合…", delegate { CreateCollectionUnder(activeCollection, null); }));
                    items.Add(MkMenu("新建文本文档", delegate { CreateManagedEntry(false, activeCollection); }));
                }
                else
                {
                    items.Add(MkMenu("新建文件夹", delegate { CreateManagedEntry(true); }));
                    items.Add(MkMenu("新建文本文档", delegate { CreateManagedEntry(false); }));
                    items.Add(MkSep());
                    items.Add(MkMenu("新建集合…", delegate { OnCreateCollection(null); }));
                }
            }
            MenuWindow mw = new MenuWindow(items, 180);
            mw.Location = FixLocation(screen, mw.Size);
            mw.Show(this);
        }

        /// <summary>集合外新建磁盘文件夹/文本文档（兼容原调用）。</summary>
        private void CreateManagedEntry(bool folder)
        {
            CreateManagedEntry(folder, null);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CreateDirectoryW(string path, IntPtr security);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", ExactSpelling = true, SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle OpenRollbackEntry(string path, uint access, uint share,
            IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            int infoClass, ref int info, uint size);

        // 先避开已登记但暂时缺失的路径，再由文件系统排他创建，防止检查后被抢占。
        private string CreateEmptyEntry(string dir, string name, bool folder, out string identity)
        {
            for (int attempt = 0; attempt < 8; attempt++)
            {
                string path = UniqueEntryDest(dir, name);
                FileImport.EnsureNoLinks(dir);
                if (folder)
                {
                    if (!CreateDirectoryW(LongPath(path), IntPtr.Zero))
                    {
                        int code = Marshal.GetLastWin32Error();
                        if (code == 80 || code == 183) continue;
                        throw new System.ComponentModel.Win32Exception(code);
                    }
                    identity = FileImport.Identity(path);
                }
                else
                {
                    FileStream created;
                    try { created = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
                    catch (IOException ex)
                    {
                        int code = ex.HResult & 0xffff;
                        if (code == 80 || code == 183) continue;
                        throw;
                    }
                    using (created) identity = FileImport.Identity(created.SafeFileHandle);
                }
                return path;
            }
            throw new IOException("新建名称被其他程序占用，请重试。");
        }

        private static bool RollbackEmptyEntry(string path, bool folder, string identity)
        {
            try
            {
                FileImport.EnsureNoLinks(path);
                // 校验期间不共享写入或删除，按同一句柄删除。系统会拒绝删除非空目录。
                const uint deleteAccess = 0x10000, shareRead = 1, openExisting = 3, backupSemantics = 0x02000000, openReparse = 0x00200000;
                using (var handle = OpenRollbackEntry(LongPath(path), deleteAccess, shareRead, IntPtr.Zero, openExisting,
                    backupSemantics | openReparse, IntPtr.Zero))
                {
                    if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    if (string.IsNullOrEmpty(identity) || FileImport.Identity(handle) != identity
                        || (!folder && new FileInfo(path).Length != 0) || FileImport.HasAlternateDataStreams(path)) return false;
                    int delete = 1;
                    if (!SetFileInformationByHandle(handle, 4, ref delete, 4))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    return true;
                }
            }
            catch (Exception ex)
            {
                Paths.LogError(new IOException("新建条目保存失败后清理文件失败: " + path, ex));
                return false;
            }
        }

        /// <summary>
        /// 资源页面在当前分类的资源存储目录新建文件夹/文本文档，重名自动追加 _1，并收录进当前分类。
        /// collectionKey 非空时，新建文本文档同时加入该集合，避免在集合内容页创建后不可见。
        /// </summary>
        private void CreateManagedEntry(bool folder, string collectionKey)
        {
            if (contentMode != SidebarControl.ContentMode.Website || !CanEditCategory(currentCategory)) return;
            if (!folder && !string.IsNullOrEmpty(collectionKey))
            {
                ResourceCollection target = FindCollectionByKey(collectionKey);
                if (target == null || !string.Equals(target.Parent, currentCategory, StringComparison.Ordinal))
                {
                    MessageDialog.Show(this, "当前集合已不存在，请返回后重试。", "新建",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }
            string name = folder ? "新建文件夹" : "新建文本文档.txt";
            List<string> roots = ActiveResourceStoreRoots();
            if (roots.Count == 0)
            {
                MessageDialog.Show(this, "未启用任何资源存储位置，请在设置 > 资源存储位置中启用至少一个位置。",
                    "新建", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            HashSet<string> tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string path = null;
            string identity = null;
            string dir = null;
            while (path == null)
            {
                string error;
                string root = ResourceStore.ChooseRoot(roots, null, folder, currentCategory, ImportOperation.Copy,
                    0, tried, out dir, out error, false);
                if (root == null)
                {
                    MessageDialog.Show(this, error ?? ResourceStore.CapacityMessage, "新建",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                bool ready = false;
                try
                {
                    FileImport.EnsureNoLinks(dir);
                    Directory.CreateDirectory(dir);
                    ready = true;
                    path = CreateEmptyEntry(dir, name, folder, out identity);
                }
                catch (Exception ex)
                {
                    if (!ready || FileImport.IsDiskFull(ex))
                    {
                        Paths.LogError(new IOException("无法使用新建位置: " + dir, ex));
                        tried.Add(root);
                        dir = null;
                        path = null;
                        continue;
                    }
                    Paths.LogError(new IOException("新建" + (folder ? "文件夹" : "文档") + "失败: " + dir, ex));
                    MessageDialog.Show(this, "新建失败：" + ex.Message, "新建",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            AddedEntry e = new AddedEntry();
            e.Path = path;
            e.Category = currentCategory;
            e.IsFolder = folder;
            e.IsResource = true;
            AddedEntryList entries = config.AddedItems;
            entries.Add(e);
            bool joined = !folder && !string.IsNullOrEmpty(collectionKey)
                && CollectionOps.AddMember(config, "add:" + path, collectionKey);
            InvalidateAddedIndex();
            if (!config.Save("physical.files.create"))
            {
                if (ReferenceEquals(entries, config.AddedItems))
                {
                    entries.Remove(e);
                    if (joined) CollectionOps.RemoveMember(config, "add:" + path, collectionKey);
                }
                bool rolledBack = RollbackEmptyEntry(path, folder, identity);
                InvalidateAddedIndex();
                MessageDialog.Show(this, "新建条目未能保存。" + (rolledBack ? "已撤销本次创建。" : "文件或目录可能已变化，请检查：\n" + path)
                    + "\n" + config.DatabaseError,
                    "新建", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            StartScan(false);
        }

        /// <summary>文档/目录条目追加「删除」项：仅限自建收录的条目（软件不适用）。</summary>
        private void AddDeleteMenu(List<MenuWindow.MenuItem> items, AppInfo app)
        {
            if (!CanDeleteEntryDisk(app)) return;
            items.Add(MkMenu("删除", delegate { ConfirmDeleteEntryDisk(app); }));
        }

        /// <summary>条目是否可按「删除」处理：自建收录的文件/文件夹条目。</summary>
        private bool CanDeleteEntryDisk(AppInfo app)
        {
            if (app == null || !app.IsFile) return false;
            if (!IsManagedMutableEntry(app)) return false;
            return FindAddedEntry(app.TargetPath, currentCategory) >= 0 || IsAddedAnywhere(app.TargetPath);
        }

        /// <summary>选中项中是否至少有一项可删除（决定多选菜单是否显示「删除」）。</summary>
        private bool AnyDeletableEntry(List<AppInfo> apps)
        {
            if (apps == null) return false;
            for (int i = 0; i < apps.Count; i++)
                if (CanDeleteEntryDisk(apps[i])) return true;
            return false;
        }

        /// <summary>右键「删除」二次确认（单条）。</summary>
        private void ConfirmDeleteEntryDisk(AppInfo app)
        {
            List<AppInfo> one = new List<AppInfo>();
            if (app != null) one.Add(app);
            ConfirmDeleteEntriesDisk(one);
        }

        private sealed class DeleteTarget
        {
            public AppInfo App;
            public string Path, Identity;
            public bool Folder, Recycle;
        }

        // 只有明确不存在才允许仅清记录；无权限、链接或读不到身份都不能推断为缺失。
        private static DeleteTarget ReadDeleteTarget(AppInfo app)
        {
            string path = app.TargetPath;
            FileImport.EnsureNoLinks(path);
            DeleteTarget target = new DeleteTarget { App = app, Path = path, Folder = app.IsFolder };
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return target; }
            catch (DirectoryNotFoundException) { return target; }
            if (((attributes & FileAttributes.Directory) != 0) != target.Folder)
                throw new IOException("文件类型已变化，请刷新后重试。");
            target.Identity = FileImport.Identity(path);
            target.Recycle = Launcher.CanUseRecycleBin(path);
            return target;
        }

        private bool MatchesDeleteTarget(DeleteTarget target)
        {
            if (!string.Equals(target.Path, target.App.TargetPath, StringComparison.OrdinalIgnoreCase)
                || !CanDeleteEntryDisk(target.App)) return false;
            DeleteTarget actual = ReadDeleteTarget(target.App);
            return actual.Folder == target.Folder && actual.Identity == target.Identity && actual.Recycle == target.Recycle;
        }

        /// <summary>右键「删除」二次确认：文件进回收站可恢复，但收录记录与归属配置会一并清理；
        /// 多选时合并为一次确认并提示数量（对齐资源管理器）。</summary>
        private bool ConfirmDeleteEntriesDisk(List<AppInfo> apps)
        {
            List<AppInfo> valid = DeletableEntries(apps);
            if (valid.Count == 0) return false;
            List<DeleteTarget> targets;
            try { targets = valid.ConvertAll(ReadDeleteTarget); }
            catch (Exception ex)
            {
                Paths.LogError(ex);
                MessageDialog.Show(this, "无法核实删除目标，未删除任何项目。请刷新后重试。\n" + ex.Message,
                    "删除", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            int missing = targets.Count(t => t.Identity == null);
            bool permanent = targets.Any(t => t.Identity != null && !t.Recycle);
            bool allMissing = missing == valid.Count;
            string msg = valid.Count == 1
                ? "删除「" + valid[0].DisplayName() + "」？"
                : "删除这 " + valid.Count + " 个项目？";
            if (allMissing)
            {
                msg += "\n原文件已不存在，将仅移除收录记录。";
            }
            else
            {
                msg += "\n文件将从资源库移除。";
                if (missing > 0)
                    msg += "\n其中 " + missing + " 个项目的原文件已不存在，将仅移除收录记录。";
                msg += permanent
                    ? "\n\n警告：选中的位置没有可用回收站，将继续永久删除，无法恢复。"
                    : "\n文件将移入回收站，可恢复；如系统无法放入回收站，会先再次确认。";
            }
            if (!ConfirmDialog.ShowDanger(allMissing ? "删除条目" : "删除文件", msg, "删除")) return false;
            string editing = textViewer != null && !textViewer.IsDisposed && textViewer.Visible ? textViewer.CurrentPath : null;
            if (!ConfirmTextViewerMutation(valid)) return false;
            // 查看器按原路径原子保存会换身份；仅接受本次确认期间它自己写出的文件。
            if (editing != null && string.Equals(editing, textViewer.CurrentPath, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(textViewer.LastSaveIdentity))
            {
                foreach (DeleteTarget target in targets)
                    if (target.Identity != null && !target.Folder && string.Equals(target.Path, editing, StringComparison.OrdinalIgnoreCase))
                        target.Identity = textViewer.LastSaveIdentity;
            }
            DeleteEntriesDisk(targets);
            return true;
        }

        /// <summary>过滤出可删除处理的条目：自建收录的文件/文件夹；原文件缺失时仅清理收录记录。</summary>
        private List<AppInfo> DeletableEntries(List<AppInfo> apps)
        {
            List<AppInfo> valid = new List<AppInfo>();
            if (apps == null) return valid;
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo a = apps[i];
                if (!CanDeleteEntryDisk(a)) continue;
                string p = a.TargetPath;
                if (string.IsNullOrEmpty(p)) continue;
                valid.Add(a);
            }
            return valid;
        }

        /// <summary>
        /// 批量删除收录的文档/目录：仍存在的磁盘文件进回收站（可恢复），已缺失的条目仅清理收录与归属配置，最后统一刷新。
        /// 与键盘/行按钮的 DeleteAddedEntry（仅移除记录）区分：本方法删除磁盘文件本身。
        /// </summary>
        private void DeleteEntriesDisk(List<DeleteTarget> targets)
        {
            HashSet<string> purged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int failed = 0;
            foreach (DeleteTarget target in targets)
            {
                if (purged.Contains(target.Path)) continue;
                List<AddedEntry> children = null;
                try
                {
                    // 目录移走后再看 Directory.Exists 已经太晚；失败时保留整棵树的收录和归属。
                    if (target.Folder && target.Identity != null) children = config.AddedItems.EntriesUnder(target.Path);
                    if (!MatchesDeleteTarget(target) || (target.Identity != null && !Launcher.DeletePath(target.Path, target.Recycle)))
                    {
                        failed++;
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    Paths.LogError(new IOException("无法核实或删除项目：" + target.Path, ex));
                    failed++;
                    continue;
                }
                CompleteTextViewerMutation(target.Path);
                if (children != null)
                {
                    foreach (AddedEntry child in children)
                    {
                        config.AddedItems.Remove(child);
                        if (purged.Add(child.Path)) PurgeEntryKeys(child.Path, "add:" + child.Path);
                    }
                    if (children.Count > 0) InvalidateAddedIndex();
                }
                purged.Add(target.Path);
                PurgeEntryConfig(target.App);
            }
            if (purged.Count > 0)
            {
                if (!config.Save("physical.files.delete"))
                    MessageDialog.Show("删除结果未能保存，磁盘文件可能已进入回收站。\n" + config.DatabaseError,
                        "删除", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                StartScan(false);
            }
            if (failed > 0)
                MessageDialog.Show("有 " + failed + " 个项目未删除，目标或回收站状态已变化，或文件被占用、权限不足。请核实后重试。", "删除",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>清理条目的持久化配置：收录记录 + Key（add:路径）派生的常用/隐藏/归属，避免残留孤儿配置。</summary>
        private void PurgeEntryConfig(AppInfo app)
        {
            if (app == null || string.IsNullOrEmpty(app.TargetPath)) return;
            foreach (AddedEntry entry in config.AddedItems.ByPath(app.TargetPath))
                if (config.AddedItems.Remove(entry)) InvalidateAddedIndex();
            PurgeEntryKeys(app.TargetPath, app.Key);
        }

        private void PurgeEntryKeys(string p, string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            config.Favorites.Remove(key);
            config.Hidden.Remove(key);
            config.CategoryOverride.Remove(key);
            config.ItemCategories.Remove(key);
            config.ExcludedCategories.Remove(key);
            foreach (List<string> order in config.ItemOrder.Values)
                for (int i = order.Count - 1; i >= 0; i--)
                    if (string.Equals(order[i], key, StringComparison.OrdinalIgnoreCase)) order.RemoveAt(i);
        }

        /// <summary>当前内容模式下条目是否应展示：资源模式=资源条目（资源分类下的本地文件/文件夹），软件模式=其余条目。</summary>
        private bool MatchesContentMode(AppInfo a)
        {
            bool resource = IsResourceEntry(a);
            return contentMode == SidebarControl.ContentMode.Website ? resource : !resource;
        }

        /// <summary>可见性判定：仅受「显示隐藏项」开关影响。</summary>
        private bool ShouldShow(AppInfo a)
        {
            return !a.IsHidden || config.ShowHidden;
        }

        /// <summary>表头排序请求：同列再点翻转方向；切换列时名称默认升序、大小/时间默认降序（大/新在前）。</summary>
        private void OnGridSortRequested(string column)
        {
            if (listSortColumn == column) listSortAsc = !listSortAsc;
            else { listSortColumn = column; listSortAsc = column == "name"; }
            grid.SetSortIndicator(listSortColumn, listSortAsc);
            searchDebounce.Stop();   // 用户主动排序时同时应用新词，避免稍后再刷一次。
            RefreshGrid(true);
        }

        /// <summary>当前列表元数据就绪后补应用大小/时间排序，避免排序比较器同步读盘。</summary>
        private void OnGridMetadataReady()
        {
            if (listSortColumn != "size" && listSortColumn != "time") return;
            RefreshGrid(true);
        }

        /// <summary>
        /// 按表头列排序当前展示列表。名称可立即排序；大小/时间仅在全部缓存就绪后排序，
        /// 未就绪时先保留默认顺序，后台完成后由 MetadataReady 触发一次统一重排。
        /// </summary>
        private void SortShown(List<AppInfo> list, string column, bool asc)
        {
            Dictionary<AppInfo, long> sizes = column == "size" ? new Dictionary<AppInfo, long>() : null;
            Dictionary<AppInfo, DateTime> times = column == "time" ? new Dictionary<AppInfo, DateTime>() : null;
            if (sizes != null || times != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    long size;
                    DateTime date;
                    if (!grid.TryGetSortValues(list[i], out size, out date)) return;
                    if (sizes != null) sizes[list[i]] = size;
                    else times[list[i]] = date;
                }
            }
            list.Sort(delegate(AppInfo x, AppInfo y)
            {
                int r;
                if (column == "name") r = string.Compare(x.DisplayName(), y.DisplayName(), StringComparison.CurrentCultureIgnoreCase);
                else if (column == "size") r = sizes[x].CompareTo(sizes[y]);
                else r = times[x].CompareTo(times[y]);
                if (!asc) r = -r;
                if (r == 0) r = string.Compare(x.DisplayName(), y.DisplayName(), StringComparison.CurrentCultureIgnoreCase);
                return r;
            });
        }

        /// <summary>统计当前可见应用总数（用于搜索态计数显示）。</summary>
        private int CountVisible()
        {
            int n = 0;
            foreach (AppInfo a in allApps)
                if (ShouldShow(a)) n++;
            return n;
        }

        private bool InCategory(AppInfo a, string category)
        {
            // 只读全集分类：全部软件=软件页面的全部条目（含手动登记的程序），全部资源=资源条目
            if (category == "全部软件") return !IsResourceEntry(a);
            if (category == "全部资源") return IsResourceEntry(a);
            if (category == "常用") return a.IsFavorite;

            List<string> excluded;
            if (config.ExcludedCategories.TryGetValue(a.Key, out excluded) && excluded.Contains(category)) return false;

            // 额外归属分类（拖放「加入分类」，多归属）：原分类保留，命中即视为属于该分类
            if (IsInExtraCategory(a, category)) return true;

            // 显式分类覆盖（含「移动到分类」结果）优先于规则归类
            string ov;
            bool overridden = config.CategoryOverride.TryGetValue(a.Key, out ov) && !string.IsNullOrEmpty(ov);
            if (overridden)
            {
                if (ov == category) return true;
                // 覆盖（移动到分类）只作用于同一模式：另一模式下的收录归属仍然有效，与列表投影一致
                return a.IsFile && IsResourceCategoryName(ov) != IsResourceCategoryName(category)
                    && IsAddedToCategory(a, category);
            }
            // 「快捷中心」：桌面收纳项 + 手动添加项
            if (category == QuickCenter)
                return a.IsDesktop || a.Category == QuickCenter || IsAddedToCategory(a, QuickCenter);
            // 内置分类：未被 override 覆盖时按规则分类；同一文件可收录在多个分类（多条收录记录），
            // 列表投影会展示每一条归属，这里也必须认，否则第二个分类里“加入集合”等操作会被判为不属于而跳过
            return a.Category == category || (a.IsFile && IsAddedToCategory(a, category));
        }

        private static bool HasSearchCharacters(string keyword)
        {
            if (string.IsNullOrEmpty(keyword)) return false;
            for (int i = 0; i < keyword.Length; i++) if (char.IsLetterOrDigit(keyword[i])) return true;
            return false;
        }

        /// <summary>无数据库搜索与数据库分支保持一致：匹配条目名、分类名或所属集合名。</summary>
        private bool MatchesSearchFields(AppInfo a, string keyword)
        {
            if (a == null) return false;
            if (Scanner.FuzzyMatch(a.Name, keyword) || Scanner.FuzzyMatch(a.Category, keyword)) return true;
            string overridden;
            if (config.CategoryOverride.TryGetValue(a.Key, out overridden) && MatchesSearchGroup(a, overridden, keyword)) return true;
            List<string> categories;
            if (config.ItemCategories.TryGetValue(a.Key, out categories))
                for (int i = 0; i < categories.Count; i++)
                    if (MatchesSearchGroup(a, categories[i], keyword)) return true;
            List<AddedEntry> entries = AddedIndexLookup(a.TargetPath);
            if (entries != null)
                for (int i = 0; i < entries.Count; i++)
                    if (MatchesSearchGroup(a, entries[i].Category, keyword)) return true;
            return a.IsDesktop && MatchesSearchGroup(a, QuickCenter, keyword);
        }

        private bool MatchesSearchGroup(AppInfo a, string group, string keyword)
        {
            if (a == null || string.IsNullOrEmpty(group) || IsSearchVirtualGroup(group) || !InCategory(a, group)) return false;
            string parent, parentCollection, name;
            if (CollectionKeys.TryParse(group, out parent, out parentCollection, out name))
                return Scanner.FuzzyMatch(name, keyword);
            return Scanner.FuzzyMatch(group, keyword);
        }

        private static bool IsSearchVirtualGroup(string group)
        {
            return group == "全部软件" || group == "全部文件" || group == "全部资源" || group == "常用";
        }

        /// <summary>分类名是否属于资源模式（内置资源分类或用户资源分类）；软件与资源分类不允许重名。</summary>
        private bool IsResourceCategoryName(string category)
        {
            return Array.IndexOf(CategoryRules.ResourceBuiltIn, category) >= 0 || category == "全部资源"
                || config.ResourceCategories.Contains(category);
        }

        /// <summary>是否为手动添加在指定分类下的条目（按路径匹配 AddedItems）。</summary>
        private bool IsAddedToCategory(AppInfo a, string category)
        {
            if (a == null || string.IsNullOrEmpty(a.TargetPath)) return false;
            List<AddedEntry> list = AddedIndexLookup(a.TargetPath);
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i].Category == category) return true;
            return false;
        }

        /// <summary>是否为拖放「加入」到指定分类的条目（额外归属，多分类；不改原分类与存储位置）。</summary>
        private bool IsInExtraCategory(AppInfo a, string category)
        {
            if (a == null || string.IsNullOrEmpty(a.Key) || string.IsNullOrEmpty(category)) return false;
            List<string> cats;
            return config.ItemCategories.TryGetValue(a.Key, out cats) && cats.Contains(category);
        }

        /// <summary>资源条目判定：按资源模式收纳登记过的本地文件/文件夹。</summary>
        private bool IsResourceEntry(AppInfo a)
        {
            if (a == null) return false;
            if (a.DatabaseKind >= 0) return a.DatabaseKind == 2;
            if (!a.IsFile) return false;
            // 资源文件一律来自带 IsResource 标记的 AddedItems 记录（改名/移动分类只改归属，不改变该记录）
            return IsAddedAsResource(a);
        }

        /// <summary>是否为按资源模式登记的手动添加条目（依据 AddedItems.IsResource 判定）。</summary>
        private bool IsAddedAsResource(AppInfo a)
        {
            if (string.IsNullOrEmpty(a.TargetPath)) return false;
            List<AddedEntry> list = AddedIndexLookup(a.TargetPath);
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i].IsResource) return true;
            return false;
        }

        /// <summary>把单个条目「加入」指定分类（多归属）；集合键（col:）同样适用。</summary>
        private void AddItemToCategory(AppInfo app, string category)
        {
            if (app == null) return;
            List<AppInfo> one = new List<AppInfo>();
            one.Add(app);
            AddItemsToCategory(one, category);
        }

        /// <summary>
        /// 批量把条目「加入」指定分类（多归属）：原分类与存储位置均不变，已在该分类则跳过；
        /// 集合键额外校验集合存在与父分类类型约束。一次落盘与刷新，避免批量操作重复刷新。
        /// </summary>
        private void AddItemsToCategory(List<AppInfo> apps, string category)
        {
            if (apps == null || apps.Count == 0) return;
            bool isCollection = CollectionKeys.IsCollectionKey(category);
            ResourceCollection col = null;
            if (isCollection)
            {
                col = FindCollectionByKey(category);
                if (col == null) return;
            }
            else if (!CanEditCategory(category)) return;

            bool changed = false;
            int mismatched = 0;
            List<Action> rollback = new List<Action>();
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo a = apps[i];
                if (a == null || string.IsNullOrEmpty(a.Key)) continue;
                if (isCollection && !CanJoinResourceCategory(a, col.Parent)) { mismatched++; continue; }
                if (InCategory(a, category)) continue;
                // 拖到侧栏分类 / 批量「加入分类」同样受资源分类类型约束（照片只收图片……），与导入一致
                if (!isCollection && !FitsTargetCategory(a, category)) { mismatched++; continue; }
                if (SetCategoryExcluded(a, category, false))
                {
                    changed = true;
                    rollback.Add(delegate { SetCategoryExcluded(a, category, true); });
                }
                if (CollectionOps.AddMember(config, a.Key, category))
                {
                    changed = true;
                    rollback.Add(delegate { CollectionOps.RemoveMember(config, a.Key, category); });
                }
            }
            string hintCategory = isCollection ? col.Parent : category;
            string skippedText = mismatched == 0 ? null
                : (changed ? "已跳过 " + mismatched + " 个类型不符的项目：" : "未添加：") + MediaRules.CategoryTypeHint(hintCategory);
            if (!changed)
            {
                if (skippedText != null) ShowNotice(skippedText);
                return;
            }
            if (!config.Save())
            {
                for (int i = rollback.Count - 1; i >= 0; i--) rollback[i]();
                ShowStatusBar("添加未保存，请检查磁盘空间和目录权限后重试。", 0, 0);
                return;
            }
            RefreshGrid();
            if (skippedText != null) ShowNotice(skippedText);
        }

        /// <summary>把单个条目从指定分类「移出」（仅移除额外归属，不影响主分类与存储位置）。</summary>
        private void RemoveItemFromCategory(AppInfo app, string category)
        {
            if (app == null) return;
            List<AppInfo> one = new List<AppInfo>();
            one.Add(app);
            RemoveItemsFromCategory(one, category);
        }

        /// <summary>批量移出分类/集合：一次落盘刷新。</summary>
        private void RemoveItemsFromCategory(List<AppInfo> apps, string category)
        {
            if (apps == null || apps.Count == 0) return;
            bool changed = false;
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo a = apps[i];
                if (a == null || string.IsNullOrEmpty(a.Key)) continue;
                if (CollectionOps.RemoveMember(config, a.Key, category)) changed = true;
            }
            if (!changed) return;
            config.Save();
            RefreshGrid();
        }

        // ===== 集合（资源分类的第二级侧边栏 + 信息页） =====

        /// <summary>集合信息页大封面尺寸（外部构建位图按此尺寸，绘制时按可用宽度缩放）。</summary>
        private const int CollectionInfoCoverW = CollectionInfoPanel.DisplayCoverWidth;
        private const int CollectionInfoCoverH = CollectionInfoCoverW * 5 / 8;

        /// <summary>是否展示集合侧边栏：仅资源模式且当前为可编辑资源分类（「全部资源」与软件模式不展示）。</summary>
        private bool CanShowCollectionSidebar
        {
            get
            {
                return collectionSidebar != null
                    && contentMode == SidebarControl.ContentMode.Website
                    && !settingsOpen
                    && addPage == null
                    && CanEditCategory(currentCategory);
            }
        }

        /// <summary>当前是否处于搜索态（搜索不展示集合信息页）。</summary>
        private bool SearchActive
        {
            get { return search != null && !string.IsNullOrEmpty((search.Text ?? string.Empty).Trim()); }
        }

        /// <summary>刷新集合侧边栏与信息页：可见性、集合列表与封面、选中态、信息页数据。</summary>
        private void UpdateCollectionUi()
        {
            // 添加页和设置页只临时遮住集合栏。保留当前位置，关闭页面时由 RefreshGrid 补做同步。
            if (addPage != null || settingsOpen) return;
            Dictionary<string, string> keyMap = pendingCollectionSidebarKeyMap;
            pendingCollectionSidebarKeyMap = null;
            if (search != null)
            {
                bool all = string.Equals(currentCategory,
                    contentMode == SidebarControl.ContentMode.Website ? "全部资源" : "全部软件", StringComparison.Ordinal);
                search.Placeholder = currentCollection != null
                    ? "在当前集合中搜索…"
                    : (all ? (contentMode == SidebarControl.ContentMode.Website ? "搜索资源…" : "搜索应用…")
                        : "在「" + currentCategory + "」中搜索…");
            }
            coverIconWaiters.Clear();   // 本次重建中仍缺图标的封面成员会由 BuildCover 重新登记
            if (!CanShowCollectionSidebar)
            {
                keyMap = null;
                currentCollection = null;   // 离开可编辑资源分类：集合上下文失效
                collectionEntered = false;
                revealActiveCollection = false;
                collectionInfo.Visible = false;
                SetCollectionSidebarVisible(false);
                return;
            }
            if (!collectionInfo.IsEditing && currentCollection != null && FindCollectionByKey(currentCollection) == null)
            {
                currentCollection = null;   // 集合已被删除等：回退「全部」
                collectionEntered = true;
                revealActiveCollection = false;
            }
            // 必须在构建可见行之前展开当前项祖先；只在显式导航时做，后台刷新不改变展开状态。
            if (revealActiveCollection && currentCollection != null)
            {
                ExpandCollectionAncestors(currentCollection);
                revealActiveCollection = false;
            }
            SetCollectionSidebarVisible(true);
            collectionSidebar.SetCreateSubfolder(!string.IsNullOrEmpty(ActiveCollectionKey));
            // 页内编辑当前集合时保留其封面位图，避免后台刷新（自动重扫/图标回调）触发 DisposeCovers 造成闪烁
            string preserveKey = collectionInfo.IsEditing ? currentCollection : null;
            collectionSidebar.SetItems(BuildCollectionItems(), preserveKey, keyMap);
            collectionSidebar.SetActive(currentCollection == null ? string.Empty : currentCollection);
            UpdateCollectionInfo();
        }

        /// <summary>同步侧边栏可见性（不重建列表，供布局前调用）；变化时重排布局让出宽度。</summary>
        private void SyncCollectionSidebarVisibility()
        {
            if (collectionSidebar == null) return;
            SetCollectionSidebarVisible(CanShowCollectionSidebar);
        }

        /// <summary>切换集合侧边栏可见性；变化时重排布局（内容区按侧边栏宽度让位）。</summary>
        private void SetCollectionSidebarVisible(bool visible)
        {
            if (collectionSidebar == null || collectionSidebarShown == visible) return;
            collectionSidebarShown = visible;
            collectionSidebar.Visible = visible;
            if (!visible)
            {
                collectionInfo.Visible = false;
                collectionInfo.Clear();   // 侧边栏收起时一并释放信息页封面
            }
            LayoutControls();
        }

        /// <summary>集合信息页：选中自定义集合、未进入内容且非搜索态时展示名称/简介/封面/进入。</summary>
        private void UpdateCollectionInfo()
        {
            if (collectionInfo.IsEditing)
            {
                collectionInfo.RefreshValidation();
                return;
            }
            // 确认离开文档期间，输入框可能已经清空，信息页仍要跟随已生效的查询。
            bool searching = !string.IsNullOrWhiteSpace(appliedSearch);
            bool show = collectionSidebarShown
                && currentCollection != null
                && !collectionEntered
                && !searching;
            if (!show)
            {
                collectionInfo.Visible = false;
                collectionInfo.Clear();   // 释放大封面位图，回到信息页时再按需重建
                return;
            }
            ResourceCollection c = FindCollectionByKey(currentCollection);
            if (c == null)
            {
                collectionInfo.Visible = false;
                collectionInfo.Clear();
                return;
            }
            int count;
            List<string> images;
            AppInfo first = CollectionSummary(currentCollection, out count, out images);
            int childFolders = 0;
            for (int i = 0; i < config.Collections.Count; i++)
            {
                ResourceCollection child = config.Collections[i];
                if (child != null && string.Equals(child.Parent, currentCategory, StringComparison.Ordinal)
                    && string.Equals(child.ParentCollection ?? string.Empty, currentCollection, StringComparison.Ordinal))
                    childFolders++;
            }
            string parentPath = string.IsNullOrEmpty(c.ParentCollection)
                ? c.Parent : CollectionKeys.DisplayPath(c.ParentCollection);
            collectionInfo.SetInfo(parentPath, c.Name, c.Description, count, childFolders, c.Cover,
                c.CoverFocusX, c.CoverFocusY,
                BuildCover(c, first, CollectionInfoCoverW, CollectionInfoCoverH),
                images);
            collectionInfo.Visible = true;
            collectionInfo.BringToFront();
        }

        /// <summary>
        /// 当前生效的集合上下文：已进入集合内容时返回集合键，否则 null。
        /// 信息页/搜索态/侧边栏不可见时，「添加/拖入」不应静默作用于集合。
        /// </summary>
        private string ActiveCollectionKey
        {
            get
            {
                return collectionSidebar != null && collectionSidebar.Visible && collectionEntered
                    && !SearchActive
                    ? currentCollection : null;
            }
        }

        /// <summary>按集合键（col:父分类/集合名）查找集合定义；格式非法或不存在返回 null。</summary>
        private ResourceCollection FindCollectionByKey(string key)
        {
            if (!CollectionKeys.IsCollectionKey(key)) return null;
            return CollectionOps.FindByKey(config, key);
        }

        /// <summary>构造当前分类下已展开分支的集合侧边栏条目；收起分支不生成行，也不查询其封面。</summary>
        private List<CollectionSidebar.Item> BuildCollectionItems()
        {
            CollectionIndex index = new CollectionIndex(config.Collections);
            PruneExpandedCollections(index);
            List<CollectionRow> rows = new List<CollectionRow>();
            HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < config.Collections.Count; i++)
            {
                ResourceCollection c = config.Collections[i];
                if (c == null || !string.Equals(c.Parent, currentCategory, StringComparison.Ordinal)
                    || !string.IsNullOrEmpty(c.ParentCollection)) continue;
                AddVisibleCollectionRow(index, c, 0, currentCategory, rows, visited);
            }

            visibleCollectionKeys.Clear();
            for (int i = 0; i < rows.Count; i++) visibleCollectionKeys.Add(rows[i].Key);

            Dictionary<string, AppInfo> firstByKey = null;
            Dictionary<string, AppInfo> firstImageByKey = null;
            if (config.Database != null) EnsureCollectionCovers(visibleCollectionKeys);
            else BuildLegacyCollectionCoverCandidates(rows, out firstByKey, out firstImageByKey);

            List<CollectionSidebar.Item> list = new List<CollectionSidebar.Item>();
            CollectionSidebar.Item all = new CollectionSidebar.Item();
            all.IsAll = true;
            all.Key = string.Empty;
            all.Name = "全部";
            list.Add(all);
            for (int i = 0; i < rows.Count; i++)
            {
                CollectionRow row = rows[i];
                CollectionSidebar.Item it = new CollectionSidebar.Item();
                it.Key = row.Key;
                it.Name = row.Collection.Name;
                it.Depth = row.Depth;
                it.Path = row.Path;
                it.ParentKey = row.Collection.ParentCollection ?? string.Empty;
                it.HasChildren = row.HasChildren;
                it.Expanded = row.Expanded;
                AppInfo first = null;
                AppInfo firstImage = null;
                if (config.Database != null)
                {
                    AppInfo image;
                    if (collectionCoverImages.TryGetValue(it.Key, out image)
                        && !IsCoverFailed(image.TargetPath, CollectionSidebar.ThumbSize, CollectionSidebar.ThumbSize))
                        firstImage = image;
                    if (firstImage == null) first = CollectionCoverFallback(it.Key);
                }
                else
                {
                    firstByKey.TryGetValue(it.Key, out first);
                    firstImageByKey.TryGetValue(it.Key, out firstImage);
                }
                it.Cover = BuildCover(row.Collection, firstImage ?? first,
                    CollectionSidebar.ThumbSize, CollectionSidebar.ThumbSize);
                list.Add(it);
            }
            return list;
        }

        private void AddVisibleCollectionRow(CollectionIndex index, ResourceCollection c, int depth,
            string parentPath, List<CollectionRow> rows, HashSet<string> visited)
        {
            string key = CollectionKeys.GetKey(c);
            if (!visited.Add(key)) return;
            CollectionRow row = new CollectionRow();
            row.Collection = c;
            row.Key = key;
            row.Depth = depth;
            row.Path = (parentPath ?? string.Empty) + " / " + c.Name;
            List<ResourceCollection> children = DirectCollectionChildren(index, key);
            row.HasChildren = children.Count > 0;
            row.Expanded = row.HasChildren && expandedCollections.Contains(key);
            rows.Add(row);
            if (!row.Expanded) return;
            for (int i = 0; i < children.Count; i++)
                AddVisibleCollectionRow(index, children[i], depth + 1, row.Path, rows, visited);
        }

        private List<ResourceCollection> DirectCollectionChildren(CollectionIndex index, string parentKey)
        {
            List<ResourceCollection> result = new List<ResourceCollection>();
            List<ResourceCollection> children = index.Children(parentKey);
            for (int i = 0; i < children.Count; i++)
            {
                ResourceCollection c = children[i];
                if (c != null && string.Equals(c.Parent, currentCategory, StringComparison.Ordinal))
                    result.Add(c);
            }
            return result;
        }

        /// <summary>旧配置路径一次扫描成员池，按集合生成首个成员与首个可用图片成员。</summary>
        private void BuildLegacyCollectionCoverCandidates(List<CollectionRow> rows,
            out Dictionary<string, AppInfo> firstByKey, out Dictionary<string, AppInfo> firstImageByKey)
        {
            firstByKey = new Dictionary<string, AppInfo>(StringComparer.Ordinal);
            firstImageByKey = new Dictionary<string, AppInfo>(StringComparer.Ordinal);
            HashSet<string> visible = new HashSet<string>(visibleCollectionKeys, StringComparer.Ordinal);
            List<AppInfo> pool = VisibleResourcePool(currentCategory);
            for (int i = 0; i < pool.Count; i++)
            {
                AppInfo a = pool[i];
                List<string> categories;
                if (a == null || string.IsNullOrEmpty(a.Key)
                    || !config.ItemCategories.TryGetValue(a.Key, out categories)) continue;
                for (int j = 0; j < categories.Count; j++)
                {
                    string key = categories[j];
                    if (!visible.Contains(key)) continue;
                    if (!firstByKey.ContainsKey(key)) firstByKey[key] = a;
                    if (firstImageByKey.ContainsKey(key) || !IsImageMember(a)
                        || IsCoverFailed(a.TargetPath, CollectionSidebar.ThumbSize, CollectionSidebar.ThumbSize)) continue;
                    firstImageByKey[key] = a;
                }
            }
        }

        private void PruneExpandedCollections(CollectionIndex index)
        {
            List<string> stale = new List<string>();
            foreach (string key in expandedCollections)
                if (index.Find(key) == null) stale.Add(key);
            for (int i = 0; i < stale.Count; i++) expandedCollections.Remove(stale[i]);
        }

        private void ExpandCollectionAncestors(string key)
        {
            ResourceCollection c = FindCollectionByKey(key);
            while (c != null && !string.IsNullOrEmpty(c.ParentCollection))
            {
                expandedCollections.Add(c.ParentCollection);
                c = FindCollectionByKey(c.ParentCollection);
            }
        }

        /// <summary>侧栏箭头或键盘触发展开/收起：只重建可见树，不刷新列表、不抢滚动位置。</summary>
        private void OnCollectionToggleRequested(string key, bool expanded)
        {
            if (collectionSidebar == null || !collectionSidebar.Visible || string.IsNullOrEmpty(key)) return;
            ResourceCollection c = FindCollectionByKey(key);
            if (c == null || !string.Equals(c.Parent, currentCategory, StringComparison.Ordinal)) return;
            if (expanded) expandedCollections.Add(key);
            else expandedCollections.Remove(key);
            string preserveKey = collectionInfo != null && collectionInfo.IsEditing ? currentCollection : null;
            collectionSidebar.SetItems(BuildCollectionItems(), preserveKey);
            collectionSidebar.SetActive(currentCollection == null ? string.Empty : currentCollection);
        }

        private void RemapExpandedCollections(Dictionary<string, string> map)
        {
            if (map == null || map.Count == 0) return;
            List<string> mapped = new List<string>();
            foreach (string key in expandedCollections)
            {
                string value;
                mapped.Add(map.TryGetValue(key, out value) ? value : key);
            }
            expandedCollections.Clear();
            for (int i = 0; i < mapped.Count; i++) expandedCollections.Add(mapped[i]);
        }

        private bool CollectionMoveEditing
        {
            get { return collectionInfo != null && collectionInfo.IsEditing; }
        }

        /// <summary>集合拖动反馈：与最终落点共用同一 MovePlan，只接受会实际改变顺序/父级的请求。</summary>
        private DragDropEffects ResolveCollectionMoveFeedback(CollectionMoveRequest request)
        {
            if (request == null || CollectionMoveEditing || !CanEditCategory(currentCategory))
                return DragDropEffects.None;
            CollectionMovePlan plan;
            string error;
            if (!CollectionOps.TryBuildMovePlan(config, request, out plan, out error)
                || plan == null || plan.NoOp || plan.Source == null
                || !string.Equals(plan.Source.Parent, currentCategory, StringComparison.Ordinal))
                return DragDropEffects.None;
            return DragDropEffects.Move;
        }

        /// <summary>执行集合拖动或右键移出：保存失败时恢复选中/进入/展开状态，不重复弹保存错误。</summary>
        private void MoveCollection(CollectionMoveRequest request)
        {
            if (request == null || CollectionMoveEditing || !CanEditCategory(currentCategory)) return;
            CollectionMovePlan plan;
            string error;
            if (!CollectionOps.TryBuildMovePlan(config, request, out plan, out error)
                || plan == null || plan.NoOp || plan.Source == null
                || !string.Equals(plan.Source.Parent, currentCategory, StringComparison.Ordinal))
                return;

            string previousCollection = currentCollection;
            bool previousEntered = collectionEntered;
            bool previousReveal = revealActiveCollection;
            HashSet<string> previousExpanded = new HashSet<string>(expandedCollections, StringComparer.Ordinal);
            int previousScroll = collectionSidebar.ScrollOffset;
            try
            {
                CollectionOps.ApplyMovePlan(config, plan);
            }
            catch (Exception ex)
            {
                Paths.LogError(ex);
                bool reloaded = config.ReloadFromDatabase(true);
                if (!reloaded) config.LoadFailed = true;
                if (reloaded)
                    RestoreCollectionMoveUi(previousCollection, previousEntered, previousReveal, previousExpanded, previousScroll);
                string message = reloaded ? "移动集合失败，已恢复原状态。\n" : "移动集合失败，无法重新读取数据，已暂停写入。请重启应用。\n";
                MessageDialog.Show(this, message + ex.Message, "移动集合",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!config.Save())
            {
                // Save 已整体回滚并重载配置；这里只需恢复不落库的导航与展开状态。
                if (!config.LoadFailed)
                    RestoreCollectionMoveUi(previousCollection, previousEntered, previousReveal, previousExpanded, previousScroll);
                return;
            }

            string mapped;
            if (currentCollection != null && plan.KeyMap.TryGetValue(currentCollection, out mapped))
                currentCollection = mapped;
            RemapExpandedCollections(plan.KeyMap);
            if (!string.IsNullOrEmpty(plan.NewParentCollection)) expandedCollections.Add(plan.NewParentCollection);
            ExpandCollectionAncestors(plan.NewRootKey);
            revealActiveCollection = currentCollection != null;
            if (plan.KeyMap.Count > 0) pendingCollectionSidebarKeyMap = plan.KeyMap;
            collectionSidebar.SetActive(currentCollection ?? string.Empty);
            RefreshGrid();
            collectionSidebar.ScrollToKey(currentCollection ?? plan.NewRootKey);
        }

        private void RestoreCollectionMoveUi(string collection, bool entered, bool reveal, HashSet<string> expanded,
            int scrollOffset)
        {
            currentCollection = collection != null && FindCollectionByKey(collection) != null ? collection : null;
            collectionEntered = entered;
            revealActiveCollection = reveal;
            expandedCollections.Clear();
            if (expanded != null)
                foreach (string key in expanded)
                    if (FindCollectionByKey(key) != null) expandedCollections.Add(key);
            collectionSidebar.SetActive(currentCollection ?? string.Empty);
            RefreshGrid();
            collectionSidebar.SetScrollOffset(scrollOffset);
        }

        /// <summary>分类内「当前可见」的资源条目池：与网格过滤同口径（ShouldShow），保证卡片计数与网格显示一致。</summary>
        private List<AppInfo> VisibleResourcePool(string category)
        {
            if (config.Database != null) return DatabaseSummary(category).Items;
            // RefreshGrid 资源分支已按 currentCategory 过滤并缓存；同分类时直接复用，避免重复遍历
            if (category == currentCategory
                && contentMode == SidebarControl.ContentMode.Website
                && cachedVisiblePool != null)
                return cachedVisiblePool;
            List<AppInfo> pool = new List<AppInfo>();
            for (int i = 0; i < allApps.Count; i++)
            {
                AppInfo a = allApps[i];
                if (!ShouldShow(a) || !IsResourceEntry(a) || !InCategory(a, category)) continue;
                pool.Add(a);
            }
            return pool;
        }

        // RefreshGrid 资源模式下的当前分类可见池缓存：供 BuildCollectionItems / CollectionSummary 复用，
        // 避免每次刷新都重复遍历 allApps（N 条目 × M 集合）。SwapApps/RefreshGrid 入口失效。
        private List<AppInfo> cachedVisiblePool;

        // 集合封面正在等待图标的成员：图标刷新只在命中这些条目时重建集合 UI，避免每批图标都整体重建。
        private readonly HashSet<AppInfo> coverIconWaiters = new HashSet<AppInfo>();

        /// <summary>
        /// 集合概览（与集合视图过滤同口径，一次遍历取全）：返回封面用首个图片成员
        /// （无图片时返回首个成员，供图标版式化）；同时输出可见成员数与图片成员路径（最多 60 张）。
        /// </summary>
        private AppInfo CollectionSummary(string key, out int count, out List<string> imagePaths)
        {
            count = 0;
            imagePaths = new List<string>();
            AppInfo first = null;
            AppInfo firstImage = null;
            ResourceCollection c = FindCollectionByKey(key);
            if (c == null) return null;
            if (config.Database != null)
            {
                CatalogPage summary = DatabaseSummary(key);
                count = summary.Total;
                foreach (AppInfo a in summary.Items)
                {
                    if (first == null) first = a;
                    if (!IsImageMember(a)) continue;
                    if (firstImage == null && !IsCoverFailed(a.TargetPath, CollectionInfoCoverW, CollectionInfoCoverH)) firstImage = a;
                    if (imagePaths.Count < 60) imagePaths.Add(a.TargetPath);
                }
                return firstImage ?? first;
            }
            List<AppInfo> pool = VisibleResourcePool(c.Parent);
            for (int i = 0; i < pool.Count; i++)
            {
                AppInfo a = pool[i];
                if (!IsInExtraCategory(a, key)) continue;
                count++;
                if (first == null) first = a;
                if (!IsImageMember(a)) continue;
                if (firstImage == null && !IsCoverFailed(a.TargetPath,
                    CollectionInfoCoverW, CollectionInfoCoverH)) firstImage = a;
                if (imagePaths.Count < 60) imagePaths.Add(a.TargetPath);
            }
            return firstImage ?? first;
        }

        /// <summary>条目是否可作为图片封面；文件有效性由后台解码校验，UI 线程不探测磁盘。</summary>
        private static bool IsImageMember(AppInfo a)
        {
            return a != null
                && !string.IsNullOrEmpty(a.TargetPath)
                && MediaRules.IsImage(a.TargetPath);
        }

        /// <summary>
        /// 构造集合封面位图（尺寸由调用方指定，所有权移交目标控件）：
        /// 用户自定义封面 → 首个成员的图片缩略图 → 首个成员的图标居中版式化；
        /// 图片按集合保存的取景焦点裁剪。全部不可用时返回 null，由控件绘制占位图形。
        /// </summary>
        private Bitmap BuildCover(ResourceCollection c, AppInfo first, int width, int height)
        {
            if (!string.IsNullOrEmpty(c.Cover) && !IsCoverFailed(c.Cover, width, height))
            {
                // UI 只取内存缓存；后台即使命中也校验时间戳，内容变化后自动更新。
                Bitmap custom = Icons.TryGetCachedCoverThumb(c.Cover, width, height, c.CoverFocusX, c.CoverFocusY);
                QueueCoverBuild(c.Cover, width, height, c.CoverFocusX, c.CoverFocusY);
                if (custom != null) return custom;
                return null;   // 自定义封面加载中保持优先；明确失败后才回退成员封面
            }
            if (first == null || string.IsNullOrEmpty(first.TargetPath)) return null;
            if (MediaRules.IsImage(first.TargetPath) && !IsCoverFailed(first.TargetPath, width, height))
            {
                Bitmap photo = Icons.TryGetCachedCoverThumb(first.TargetPath, width, height, c.CoverFocusX, c.CoverFocusY);
                QueueCoverBuild(first.TargetPath, width, height, c.CoverFocusX, c.CoverFocusY);
                if (photo != null) return photo;
                return null;
            }
            // 非图片成员复用图标后台加载结果；尚未到位时显示占位，绝不在此同步调用 Icons.Extract。
            Bitmap icon = first.Icon ?? first.SmallIcon;
            if (icon == null) { coverIconWaiters.Add(first); return null; }   // 图标到位后由 FlushIconRefresh 重建封面
            // 非图片成员只取原始图标，不随照片缓存扩容而增加图标周围的留白。
            if (width == CollectionInfoCoverW) return ComposeIconCover(icon, 320, 200);
            return ComposeIconCover(icon, width, height);
        }

        /// <summary>
        /// 后台补齐封面缩略图缓存：解码完成后触发集合 UI 重建（此时缓存命中，封面即刻显示）。
        /// 进行中/已失败（本会话内）不重复排队；失败仅进程级去重，文件修复后下次启动可再试。
        /// </summary>
        private static string CoverRequestKey(string path, int width, int height)
        {
            return path + "|" + width + "x" + height;
        }

        private bool IsCoverFailed(string path, int width, int height)
        {
            if (string.IsNullOrEmpty(path)) return false;
            lock (coverPending) return coverFailed.Contains(CoverRequestKey(path, width, height));
        }

        private void QueueCoverBuild(string path, int width, int height, float focusX, float focusY)
        {
            if (string.IsNullOrEmpty(path)) return;
            string key = CoverRequestKey(path, width, height);
            lock (coverPending)
            {
                if (coverPending.Contains(key) || coverFailed.Contains(key)) return;
                coverPending.Add(key);
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                Bitmap bmp = null;
                bool cacheHit = false;
                try { bmp = Icons.LoadCoverThumb(path, width, height, focusX, focusY, out cacheHit); }
                catch { bmp = null; }
                lock (coverPending)
                {
                    coverPending.Remove(key);
                    if (bmp == null) coverFailed.Add(key);
                }
                if (bmp != null) bmp.Dispose();   // 缓存持有独立副本，这里只为后台校验/解码
                // 命中未变化无需刷新；首次完成、文件变化或失败回退时重建集合 UI。
                if (!cacheHit) RunOnUi((Action)delegate { UpdateCollectionUi(); });
            });
        }

        /// <summary>把文件图标居中版式化到封面尺寸（透明底，与卡片底色自然融合）。</summary>
        private static Bitmap ComposeIconCover(Bitmap icon, int width, int height)
        {
            try
            {
                Bitmap bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    // 留白按封面高度自适应：大封面留边明显，小缩略图不留过多空白
                    int pad = Math.Max(4, height / 10);
                    int s = Math.Min(Math.Min(icon.Width, icon.Height), height - pad);
                    if (s < 1) s = 1;
                    g.DrawImage(icon, new Rectangle((width - s) / 2, (height - s) / 2, s, s));
                }
                return bmp;
            }
            catch { return null; }
        }

        /// <summary>进入集合内容（双击集合 / 信息页「进入」）：网格过滤为集合成员；空键表示「全部」。</summary>
        private void EnterCollection(string key)
        {
            if (!collectionSidebar.Visible) return;
            if (!string.IsNullOrEmpty(key) && FindCollectionByKey(key) == null) return;
            if (!TryLeaveCollectionEdit()) return;
            if (string.IsNullOrEmpty(key))
            {
                currentCollection = null;
                collectionEntered = true;
                revealActiveCollection = false;
            }
            else
            {
                currentCollection = key;
                collectionEntered = true;
                revealActiveCollection = true;
            }
            collectionSidebar.SetActive(key ?? string.Empty);
            RefreshGrid();
            collectionSidebar.ScrollToKey(key ?? string.Empty);
        }

        /// <summary>单击集合：全部直接展示内容网格；自定义集合停留信息页（名称/简介/封面/进入）。</summary>
        private void OnCollectionSelected(string key)
        {
            if (!collectionSidebar.Visible) return;
            if (collectionInfo.IsEditing && !collectionInfo.IsCreating && key == currentCollection) return;
            if (!string.IsNullOrEmpty(key) && FindCollectionByKey(key) == null) return;
            if (!TryLeaveCollectionEdit()) return;
            if (string.IsNullOrEmpty(key))
            {
                currentCollection = null;
                collectionEntered = true;
                revealActiveCollection = false;
            }
            else
            {
                currentCollection = key;
                collectionEntered = false;
                revealActiveCollection = true;
            }
            collectionSidebar.SetActive(key ?? string.Empty);
            RefreshGrid();
            collectionSidebar.ScrollToKey(key ?? string.Empty);
        }

        /// <summary>新建一级集合（当前分类为父分类）。</summary>
        private void OnCreateCollection(List<AppInfo> appsToJoin)
        {
            CreateCollectionUnder(null, appsToJoin);
        }

        private bool ResolveCollectionCreationParent(string parentCollectionKey, out ResourceCollection parent,
            out string root, out string error)
        {
            parent = null;
            root = currentCategory;
            error = null;
            if (string.IsNullOrEmpty(parentCollectionKey)) return true;
            parent = FindCollectionByKey(parentCollectionKey);
            if (parent == null)
            {
                error = "当前集合已不存在，请返回后重试。";
                return false;
            }
            if (!string.Equals(parent.Parent, currentCategory, StringComparison.Ordinal))
            {
                error = "当前集合不再属于该资源分类，请返回后重试。";
                return false;
            }
            root = parent.Parent;
            return true;
        }

        /// <summary>集合右键菜单：新建子集合 / 移到最外层 / 编辑 / 导出 / 删除。</summary>
        private void ShowCollectionMenu(string key, Point screen)
        {
            ResourceCollection c = FindCollectionByKey(key);
            if (c == null) return;
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            items.Add(MkMenu("新建子集合…", delegate { CreateCollectionUnder(key, null); }));
            if (!string.IsNullOrEmpty(c.ParentCollection) && !CollectionMoveEditing)
            {
                items.Add(MkMenu("移到最外层", delegate
                {
                    CollectionMoveRequest request = new CollectionMoveRequest();
                    request.SourceKey = key;
                    request.Kind = CollectionMoveKind.ToRoot;
                    MoveCollection(request);
                }));
            }
            items.Add(MkSep());
            items.Add(MkMenu("编辑集合…", delegate { EditCollection(c); }));   // 进入信息页页内编辑，不弹对话框
            items.Add(MkMenu("导出…", delegate { ExportCollection(c); }));      // 复制到所选文件夹，见 MainForm.CollectionExport.cs
            items.Add(MkMenu("删除集合", delegate { DeleteCollection(c); }));
            MenuWindow mw = new MenuWindow(items, 160);
            mw.Location = FixLocation(screen, mw.Size);
            mw.Show(this);
        }

        /// <summary>编辑集合：选中该集合进入信息页，并直接切换为页内编辑态（不再弹出编辑对话框）。</summary>
        private void EditCollection(ResourceCollection c)
        {
            if (c == null) return;
            string key = CollectionKeys.GetKey(c);
            if (collectionInfo.IsEditing && !collectionInfo.IsCreating && key == currentCollection) return;
            if (search.Text.Length > 0 && textViewer.Visible && !textViewer.ConfirmLeave()) return;
            if (!TryLeaveCollectionEdit()) return;
            currentCollection = key;
            collectionEntered = false;
            revealActiveCollection = true;
            collectionSidebar.SetActive(key);
            // 搜索态会隐藏信息页；清空时 TextChanged 同步刷新，不能再刷第二次。
            if (search.Text.Length > 0) search.Text = string.Empty;
            else RefreshGrid();
            collectionSidebar.ScrollToKey(key);
            collectionInfo.BeginEdit(c.Parent, c.ParentCollection);
        }

        /// <summary>受管封面目录：粘贴生成的封面统一存放于此，便于清理且不污染资源库。</summary>
        private static string ManagedCoverDir
        {
            get
            {
                return Path.Combine(Paths.DataDir, "CollectionCovers");
            }
        }

        /// <summary>把粘贴的封面位图保存为 PNG（受管目录），返回路径；失败返回 null。</summary>
        private static string SaveManagedCoverImage(Bitmap bmp)
        {
            try
            {
                string dir = ManagedCoverDir;
                SafeDirectory.EnsureNoLinks(dir);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "cover_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")
                    + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".png");
                using (FileStream stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    bmp.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                return file;
            }
            catch (Exception ex) { Paths.LogError(ex); return null; }
        }

        /// <summary>只清理受管目录直属的 PNG 文件，拒绝路径穿越、数据流和重解析点。</summary>
        private void DeleteManagedCoverIfUnused(string oldPath, string newPath)
        {
            if (string.IsNullOrEmpty(oldPath) || config.LoadFailed) return;
            try
            {
                string dir = ManagedCoverDir;
                if (!oldPath.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return;
                string leaf = oldPath.Substring(dir.Length + 1);
                if (leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !leaf.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return;
                string file = Path.Combine(dir, leaf);
                if (SamePath(file, newPath)) return;
                foreach (ResourceCollection collection in config.Collections)
                    if (collection != null && SamePath(collection.Cover, file)) return;
                SafeDirectory.EnsureNoLinks(file);
                File.Delete(file);
            }
            catch (Exception ex) { Paths.LogError(ex); }
        }

        /// <summary>封面取景焦点夹紧到 0~1（NaN 回退居中）。</summary>
        private static float ClampFocus(float v)
        {
            if (float.IsNaN(v)) return 0.5F;
            if (v < 0F) return 0F;
            if (v > 1F) return 1F;
            return v;
        }

        // 信息页「更换封面」：OnCollectionPickCover 见 MainForm.CoverPage.cs（选封面页嵌在主窗口里，不另弹窗口）

        /// <summary>信息页「恢复自动」：按首个图片成员重新生成预览（无图片成员时回退版式化封面）。</summary>
        private void OnCollectionAutoCover()
        {
            ResourceCollection c = FindCollectionByKey(currentCollection);
            if (c == null) return;
            int count;
            List<string> images;
            AppInfo first = CollectionSummary(currentCollection, out count, out images);
            if (first != null && IsImageMember(first)
                && !IsCoverFailed(first.TargetPath, CollectionInfoCoverW, CollectionInfoCoverH))
            {
                collectionInfo.SetEditCoverPath(string.Empty, first.TargetPath);
                return;
            }
            ResourceCollection auto = new ResourceCollection();
            auto.Name = c.Name;
            auto.Parent = c.Parent;
            auto.Description = c.Description;
            auto.Cover = string.Empty;   // 忽略自定义封面，仅按成员生成
            collectionInfo.SetEditCoverBitmap(string.Empty,
                BuildCover(auto, first, CollectionInfoCoverW, CollectionInfoCoverH));
        }

        /// <summary>删除集合：仅移除定义与成员归属，文件保留在父分类（相簿删除语义）。</summary>
        private void DeleteCollection(ResourceCollection c)
        {
            List<ResourceCollection> subtree = CollectionOps.Subtree(config, c);
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < subtree.Count; i++) keys.Add(CollectionKeys.GetKey(subtree[i]));
            int affected = CollectionOps.CountAffectedMembers(config, subtree);
            string childText = subtree.Count > 1 ? "及其 " + (subtree.Count - 1) + " 个子集合" : string.Empty;
            if (!ConfirmDialog.ShowDanger("删除集合",
                "删除集合「" + c.Name + "」" + childText + "？\n将移除 " + affected + " 项资源的集合归属；不会删除磁盘文件。",
                "删除")) return;
            List<string> covers = new List<string>();
            for (int i = 0; i < subtree.Count; i++)
                if (!string.IsNullOrEmpty(subtree[i].Cover)) covers.Add(subtree[i].Cover);
            string browsingKey = currentCollection;
            bool browsingRemoved = browsingKey != null && keys.Contains(browsingKey);
            CollectionOps.RemoveSubtree(config, c);
            if (!config.Save())
            {
                MessageDialog.Show(this, "删除集合未能保存。\n" + config.DatabaseError, "删除集合",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                currentCollection = browsingKey == null || FindCollectionByKey(browsingKey) == null ? null : browsingKey;
                RefreshGrid();
                return;
            }
            foreach (string removedKey in keys) expandedCollections.Remove(removedKey);
            if (browsingRemoved)
            {
                string fallbackKey = NearestSurvivingCollectionAncestor(browsingKey, keys);
                currentCollection = fallbackKey != null && FindCollectionByKey(fallbackKey) != null
                    ? fallbackKey : null;
                collectionEntered = true;
                revealActiveCollection = currentCollection != null;
            }
            for (int i = 0; i < covers.Count; i++) DeleteManagedCoverIfUnused(covers[i], null);
            RefreshGrid();
            if (browsingRemoved && currentCollection != null)
                collectionSidebar.ScrollToKey(currentCollection);
        }

        /// <summary>删除子树后沿父链返回最近仍存在的集合键；没有幸存祖先时返回 null。</summary>
        private static string NearestSurvivingCollectionAncestor(string removedKey, HashSet<string> removedKeys)
        {
            string key = removedKey;
            while (!string.IsNullOrEmpty(key) && removedKeys != null && removedKeys.Contains(key))
            {
                string parent, parentCollection, name;
                if (!CollectionKeys.TryParse(key, out parent, out parentCollection, out name)) return null;
                key = parentCollection;
            }
            return string.IsNullOrEmpty(key) ? null : key;
        }

        /// <summary>
        /// 条目右键「加入集合…」级联子项：按集合树逐级列出当前分类下的文件夹；
        /// 集合内容页内新建时在当前集合下创建子集合。
        /// </summary>
        private List<MenuWindow.MenuItem> BuildJoinCollectionItems(List<AppInfo> targets)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            if (targets == null || targets.Count == 0) return items;
            CollectionIndex index = new CollectionIndex(config.Collections);
            List<ResourceCollection> roots = CollectionChildrenForMenu(index, null);
            HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
            items.AddRange(BuildJoinCollectionSubmenu(index, roots, targets, visited));
            if (items.Count > 0) items.Add(MkSep());
            string activeCollection = ActiveCollectionKey;
            if (!string.IsNullOrEmpty(activeCollection))
                items.Add(MkMenu("新建子集合并添加…", delegate { CreateCollectionUnder(activeCollection, targets); }));
            else
                items.Add(MkMenu("新建集合…", delegate { OnCreateCollection(targets); }));
            return items;
        }

        private List<MenuWindow.MenuItem> BuildJoinCollectionSubmenu(CollectionIndex index,
            List<ResourceCollection> collections, List<AppInfo> targets, HashSet<string> visited)
        {
            List<MenuWindow.MenuItem> result = new List<MenuWindow.MenuItem>();
            for (int i = 0; i < collections.Count; i++)
            {
                ResourceCollection c = collections[i];
                string key = CollectionKeys.GetKey(c);
                if (!visited.Add(key)) continue;
                bool addable = CanJoinCollection(targets, c, key);
                List<ResourceCollection> children = CollectionChildrenForMenu(index, key);
                if (children.Count == 0)
                {
                    MenuWindow.MenuItem leaf = MkMenu(c.Name, delegate { AddItemsToCategory(targets, key); });
                    leaf.Disabled = !addable;
                    result.Add(leaf);
                    continue;
                }
                List<MenuWindow.MenuItem> sub = new List<MenuWindow.MenuItem>();
                MenuWindow.MenuItem self = MkMenu("添加到「" + c.Name + "」", delegate { AddItemsToCategory(targets, key); });
                self.Disabled = !addable;
                sub.Add(self);
                sub.Add(MkSep());
                sub.AddRange(BuildJoinCollectionSubmenu(index, children, targets, visited));
                result.Add(MkSubMenu(c.Name, sub));
            }
            return FitCollectionMenu(result);
        }

        private List<ResourceCollection> CollectionChildrenForMenu(CollectionIndex index, string parentKey)
        {
            List<ResourceCollection> result = new List<ResourceCollection>();
            List<ResourceCollection> children = index.Children(parentKey ?? string.Empty);
            for (int i = 0; i < children.Count; i++)
            {
                ResourceCollection c = children[i];
                if (c != null && string.Equals(c.Parent, currentCategory, StringComparison.Ordinal)) result.Add(c);
            }
            result.Sort(delegate(ResourceCollection a, ResourceCollection b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return result;
        }

        private bool CanJoinCollection(List<AppInfo> targets, ResourceCollection c, string key)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                AppInfo a = targets[i];
                if (a == null || IsInExtraCategory(a, key)) continue;
                if (CanJoinResourceCategory(a, c.Parent)) return true;
            }
            return false;
        }

        /// <summary>返回条目所属的全部分类名（逗号分隔），供列表「所属」字段与属性对话框使用。</summary>
        private string GetCategoryText(AppInfo a)
        {
            if (a == null) return string.Empty;
            PrefetchAddedForShown();
            List<string> cats = new List<string>();
            if (!string.IsNullOrEmpty(a.Category)) cats.Add(a.Category);
            if (a.IsFavorite) cats.Add("常用");
            if (a.IsDesktop || a.Category == QuickCenter || IsAddedToCategory(a, QuickCenter))
                if (!cats.Contains(QuickCenter)) cats.Add(QuickCenter);
            // 拖放「加入」的额外归属分类（排除 col: 集合键：集合是分类内分组，不进「所属」列）
            List<string> extra;
            if (!string.IsNullOrEmpty(a.Key) && config.ItemCategories.TryGetValue(a.Key, out extra))
            {
                for (int i = 0; i < extra.Count; i++)
                    if (!CollectionKeys.IsCollectionKey(extra[i]) && !cats.Contains(extra[i]))
                        cats.Add(extra[i]);
            }
            // 自定义分类通过 override 已体现在 a.Category
            cats.RemoveAll(delegate(string category) { return !InCategory(a, category); });
            return string.Join(", ", cats.ToArray());
        }

        private bool addedPrefetchPending;   // RefreshGrid 后置位：列表「所属」列首次取文本时整页预读路径记录

        /// <summary>列表逐行计算「所属」会按路径查询 AddedItems：首次时用一个连接预读当前页全部路径。</summary>
        private void PrefetchAddedForShown()
        {
            if (!addedPrefetchPending) return;
            addedPrefetchPending = false;
            if (config.Database == null) return;
            List<string> paths = new List<string>(shownApps.Count);
            foreach (AppInfo app in shownApps) paths.Add(app.TargetPath);
            try { config.AddedItems.Prefetch(paths); }
            catch (Exception ex) { Paths.LogError(ex); }   // 预读失败不影响逐条查询
        }

        private bool IsCustomCategory(string name)
        {
            return config.CustomCategories.Contains(name);
        }

        /// <summary>名称是否已属于指定模式；软件与资源的分类在数据库中共用分组键，必须全局唯一。</summary>
        private bool CategoryNameInUse(string name, bool resource)
        {
            foreach (string item in resource
                ? CategoryRules.ResourceBuiltIn.Concat(config.ResourceCategories)
                : CategoryRules.BuiltIn.Concat(config.CustomCategories))
                if (string.Equals(item, name, StringComparison.OrdinalIgnoreCase)) return true;
            string[] pseudo = resource ? CategoryRules.ResourceReservedNames : CategoryRules.SoftwareReservedNames;
            foreach (string item in pseudo)
                if (string.Equals(item, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>新建/改名前的完整校验；except 用于改名时忽略自身旧名。</summary>
        private string CategoryNameError(string name, bool resource, string except)
        {
            string error = CategoryRules.ValidateName(name);
            if (error != null) return error;
            if (!string.Equals(name, except, StringComparison.OrdinalIgnoreCase)
                && CategoryNameInUse(name, resource)) return "分类「" + name + "」已存在。";
            if (!string.Equals(name, except, StringComparison.OrdinalIgnoreCase)
                && CategoryNameInUse(name, !resource)) return "分类「" + name + "」已存在于" + (resource ? "软件" : "资源") + "模式，两个模式不能使用同名分类。";
            return null;
        }

        /// <summary>侧栏底部「+ 新建分类」：按当前内容模式创建软件自定义分类或资源自定义分类。</summary>
        private void OnAddCategory()
        {
            CategoryEditDialog.Result edit = CategoryEditDialog.Show(
                "新建分类", "分类名称", null, CategoryIconKind.Folder);
            if (edit == null) return;
            string name = (edit.Name ?? string.Empty).Trim();
            bool resource = contentMode == SidebarControl.ContentMode.Website;
            List<string> cats = resource ? config.ResourceCategories : config.CustomCategories;
            string error = CategoryNameError(name, resource, null);
            if (error != null)
            {
                MessageDialog.Show(error, "新建分类", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            cats.Add(name);
            config.CategoryIconNames[CategoryIconKey(name)] = edit.Icon.ToString();
            config.Save();
            RebuildSidebar();
            OnSidebarSelect(name);
        }

        /// <summary>自定义分类右键菜单：重命名 / 删除（资源模式下作用于资源自定义分类）。</summary>
        private void OnCategoryContext(string category, Point screen)
        {
            bool custom = contentMode == SidebarControl.ContentMode.Website
                ? config.ResourceCategories.Contains(category)
                : IsCustomCategory(category);
            if (!custom) return;
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            items.Add(MkMenu("重命名…", delegate { RenameCategory(category); }));
            items.Add(MkMenu("更改图标…", delegate { ChangeCategoryIcon(category); }));
            items.Add(MkMenu("删除分类", delegate { DeleteCategory(category); }));
            MenuWindow mw = new MenuWindow(items, 160);
            mw.Location = FixLocation(screen, mw.Size);
            mw.Show(this);
        }

        private void ChangeCategoryIcon(string category)
        {
            CategoryIconKind current = GetCategoryIcon(category);
            CategoryIconKind? selected = CategoryIconDialog.Show(current);
            if (!selected.HasValue) return;
            config.CategoryIconNames[CategoryIconKey(category)] = selected.Value.ToString();
            config.Save();
            RebuildSidebar();
        }

        /// <summary>重命名自定义分类（软件/资源按当前内容模式），并同步所有引用该分类的配置。</summary>
        private void RenameCategory(string oldName)
        {
            CategoryIconKind oldIcon = GetCategoryIcon(oldName);
            CategoryEditDialog.Result edit = CategoryEditDialog.Show(
                "重命名分类", "分类名称", oldName, oldIcon);
            if (edit == null) return;
            ApplyCategoryRename(oldName, (edit.Name ?? string.Empty).Trim(), edit.Icon);
        }

        /// <summary>应用分类改名/改图标；返回是否有改动被应用（校验失败或无变化返回 false）。</summary>
        private bool ApplyCategoryRename(string oldName, string name, CategoryIconKind icon)
        {
            CategoryIconKind oldIcon = GetCategoryIcon(oldName);
            if (name == oldName && icon == oldIcon) return false;
            bool resource = contentMode == SidebarControl.ContentMode.Website;
            List<string> cats = resource ? config.ResourceCategories : config.CustomCategories;
            string error = CategoryNameError(name, resource, oldName);
            if (error != null)
            {
                MessageDialog.Show(error, "重命名分类", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            if (name == oldName)
            {
                // 只改图标：不能走下面的改名迁移，否则排序等按分类名存的记录会被“先赋给自己再删除”而丢失。
                config.CategoryIconNames[CategoryIconKey(name)] = icon.ToString();
                config.Save();
                RebuildSidebar();
                return true;
            }
            // 旧名称已同时被另一模式使用：数据库里两边是同一行，改名会连带搬走另一边的成员。
            if (CategoryNameInUse(oldName, !resource))
            {
                MessageDialog.Show("「" + oldName + "」同时在软件和资源模式中使用，无法安全重命名。\n请先删除另一模式的同名分类。",
                    "重命名分类", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            int idx = cats.IndexOf(oldName);
            config.QueueCategoryRename(oldName, name);
            if (idx >= 0) cats[idx] = name;
            string oldIconKey = CategoryIconKey(oldName);
            string newIconKey = CategoryIconKey(name);
            string savedIconName;
            if (config.CategoryIconNames.TryGetValue(oldIconKey, out savedIconName))
            {
                config.CategoryIconNames[newIconKey] = savedIconName;
                config.CategoryIconNames.Remove(oldIconKey);
            }
            else if (config.CategoryIconNames.TryGetValue(oldName, out savedIconName))
                config.CategoryIconNames[newIconKey] = savedIconName;
            config.CategoryIconNames[newIconKey] = icon.ToString();
            RemoveLegacyCategoryIconIfUnused(oldName);
            // 同步所有指向旧分类的 override 与 added items
            List<string> keys = new List<string>(config.CategoryOverride.Keys);
            foreach (string k in keys)
                if (config.CategoryOverride[k] == oldName) config.CategoryOverride[k] = name;
            if (config.Database == null)
                foreach (AddedEntry e in config.AddedItems)
                    if (e.Category == oldName) e.Category = name;
            // 同步额外归属记录（拖放「加入分类」结果），避免改名后条目丢失归属
            foreach (List<string> extra in config.ItemCategories.Values)
                for (int i = 0; i < extra.Count; i++)
                    if (extra[i] == oldName) extra[i] = name;
            foreach (List<string> excluded in config.ExcludedCategories.Values)
                for (int i = 0; i < excluded.Count; i++)
                    if (excluded[i] == oldName) excluded[i] = name;
            // 同步排序记录中的分类名
            if (config.ItemOrder.ContainsKey(oldName))
            {
                config.ItemOrder[name] = config.ItemOrder[oldName];
                config.ItemOrder.Remove(oldName);
            }
            // 视图模式按分类名记忆：改名后一并迁移，避免新名字丢失网格/列表偏好
            bool viewMode;
            if (config.CategoryViewMode.TryGetValue(oldName, out viewMode))
            {
                config.CategoryViewMode[name] = viewMode;
                config.CategoryViewMode.Remove(oldName);
            }
            if (!resource)
            {
                for (int i = 0; i < config.SidebarOrder.Count; i++)
                    if (config.SidebarOrder[i] == oldName) config.SidebarOrder[i] = name;
            }
            // 同步该分类下的集合：父分类与成员归属键随改名迁移；
            // 若正浏览其下某个集合，集合键一并跟随（browsing.Parent 已被 RenameParent 就地更新）
            ResourceCollection browsing = currentCollection == null ? null : FindCollectionByKey(currentCollection);
            if (resource) CollectionOps.RenameParent(config, oldName, name);
            string browsingNewKey = browsing != null && browsing.Parent == name
                ? CollectionKeys.GetKey(browsing) : null;
            if (!config.Save()) return false;
            if (resource)
            {
                string oldBase = CollectionKeys.Prefix + oldName;
                string newBase = CollectionKeys.Prefix + name;
                List<string> mapped = new List<string>();
                foreach (string key in expandedCollections)
                {
                    if (key.StartsWith(oldBase + "/", StringComparison.Ordinal))
                        mapped.Add(newBase + key.Substring(oldBase.Length));
                    else mapped.Add(key);
                }
                expandedCollections.Clear();
                for (int i = 0; i < mapped.Count; i++) expandedCollections.Add(mapped[i]);
            }
            if (browsingNewKey != null) currentCollection = browsingNewKey;
            if (currentCategory == oldName) currentCategory = name;
            RebuildSidebar();
            RefreshGrid();
            return true;
        }

        /// <summary>删除自定义分类（软件/资源按当前内容模式）；分类下条目回归默认归属。</summary>
        private void DeleteCategory(string category)
        {
            bool resource = contentMode == SidebarControl.ContentMode.Website;
            // 跨模式同名：两边共用同名分组，按名称清理会波及另一模式。正常情况下启动时已拆分，这里兜底拒绝
            if (CategoryNameInUse(category, !resource))
            {
                MessageDialog.Show(this, "「" + category + "」同时在软件和资源模式中使用，暂不能删除。\n请重新启动程序完成同名分类拆分后再删除。",
                    "删除分类", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!ConfirmDialog.ShowDanger("删除分类", "删除分类「" + category + "」？\n该分类下的条目将回归默认分类。", "删除")) return;
            List<string> collectionCovers = new List<string>();
            List<string> removedCollectionKeys = new List<string>();
            if (resource)
                foreach (ResourceCollection c in config.Collections)
                {
                    if (c.Parent != category) continue;
                    removedCollectionKeys.Add(CollectionKeys.GetKey(c));
                    if (!string.IsNullOrEmpty(c.Cover)) collectionCovers.Add(c.Cover);
                }
            ResourceCollection browsing = currentCollection == null ? null : FindCollectionByKey(currentCollection);
            bool browsingRemoved = resource && browsing != null && browsing.Parent == category;
            if (resource) config.ResourceCategories.Remove(category);
            else config.CustomCategories.Remove(category);
            List<string> keys = new List<string>(config.CategoryOverride.Keys);
            foreach (string k in keys)
                if (config.CategoryOverride[k] == category) config.CategoryOverride.Remove(k);
            // 只查询该分类下的条目：分类删除不应在 UI 线程遍历整张 added_items 表
            foreach (AddedEntry e in config.AddedItems.InCategory(category))
                e.Category = resource ? "文件" : CategoryRules.Classify(Path.GetFileName(e.Path));
            // 清理指向已删分类的额外归属记录
            foreach (List<string> extra in config.ItemCategories.Values)
                extra.Remove(category);
            foreach (List<string> excluded in config.ExcludedCategories.Values)
                excluded.Remove(category);
            config.ItemOrder.Remove(category);
            config.CategoryViewMode.Remove(category);
            config.CategoryIconNames.Remove(CategoryIconKey(category));
            RemoveLegacyCategoryIconIfUnused(category);
            if (!resource) config.SidebarOrder.Remove(category);
            // 清理该分类下的集合定义与成员归属键，避免留下无法进入的孤儿集合
            if (resource) CollectionOps.RemoveByParent(config, category);
            if (!config.Save())
            {
                MessageDialog.Show(this, "删除分类未能保存。\n" + config.DatabaseError, "删除分类",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                RefreshGrid();
                return;
            }
            for (int i = 0; i < removedCollectionKeys.Count; i++) expandedCollections.Remove(removedCollectionKeys[i]);
            if (currentCategory == category) currentCategory = resource ? "全部资源" : "全部软件";
            if (browsingRemoved)
            {
                currentCollection = null;
                collectionEntered = true;
                revealActiveCollection = false;
            }
            foreach (string cover in collectionCovers) DeleteManagedCoverIfUnused(cover, null);
            RebuildSidebar();
            OnSidebarSelect(currentCategory);   // 同步侧栏选中、视图模式、添加按钮可见性与列表
        }

        private void UpdateCount(int shown, int total)
        {
            countLabel.Text = shown.ToString() + " / " + total.ToString();
        }

        // ===== 启动与菜单 =====

        private void OnLaunch(AppInfo app)
        {
            bool localFile = IsLocalViewerFile(app);
            bool resourceFile = localFile && app.IsFile
                && contentMode == SidebarControl.ContentMode.Website;
            // 本地图片：应用内查看器直接浏览大图，不再调起系统图片查看器
            if (localFile && MediaRules.IsImage(app.TargetPath))
            {
                ShowImageViewer(app);
                return;
            }
            if (resourceFile && MediaRules.IsPdf(app.TargetPath))
            {
                ShowImageViewer(app);
                return;
            }
            if (resourceFile && MediaRules.IsText(app.TargetPath))
            {
                ShowTextViewer(app);
                return;
            }
            if (resourceFile && MediaRules.IsArchive(app.TargetPath))
            {
                ShowArchiveViewer(app);
                return;
            }
            // 本地视频：应用内 libmpv 播放器直接播放（不调起外部播放器）
            if (app != null && !app.IsFolder
                && MediaRules.IsVideo(app.TargetPath) && File.Exists(app.TargetPath))
            {
                ShowVideoPlayer(app);
                return;
            }
            if (app != null && !app.IsFolder
                && MediaRules.IsAudio(app.TargetPath) && File.Exists(app.TargetPath))
            {
                ShowMusicPlayer(app);
                return;
            }
            if (resourceFile)
            {
                if (!Launcher.OpenWith(app.TargetPath))
                    MessageDialog.Show(this, "无法启动 Windows 打开方式选择器。", "打开文件", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Launcher.Launch(app);
        }

        /// <summary>
        /// 多选「打开」：图片/视频共用内置查看器与播放器，同一时刻只展示一个窗口，
        /// 故以右键项（或首个媒体项）为浏览起点打开一次；其余文件/文件夹逐项交给系统打开。
        /// </summary>
        private void OpenItems(List<AppInfo> apps, AppInfo clicked)
        {
            if (apps == null || apps.Count == 0) return;
            if (apps.Count == 1) { OnLaunch(apps[0]); return; }

            AppInfo embedded = IsEmbeddedViewerItem(clicked) ? clicked : null;
            if (embedded == null)
            {
                for (int i = 0; i < apps.Count; i++)
                {
                    if (IsEmbeddedViewerItem(apps[i])) { embedded = apps[i]; break; }
                }
            }
            if (embedded != null && !TryOpenSelectedDocuments(apps, embedded, false)) OnLaunch(embedded);
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo a = apps[i];
                if (a == null || object.ReferenceEquals(a, embedded) || IsEmbeddedViewerItem(a)) continue;
                OnLaunch(a);
            }
        }

        // 右键「打开」另行启动外部文件；回车只浏览首项所属的文档序列。
        private bool TryOpenSelectedDocuments(List<AppInfo> apps, AppInfo first, bool keyboard)
        {
            if (contentMode != SidebarControl.ContentMode.Website || !IsLocalViewerFile(first) || !first.IsFile) return false;
            bool text = MediaRules.IsText(first.TargetPath);
            bool image = !text && (MediaRules.IsPdf(first.TargetPath)
                || (currentCategory == "证件" && MediaRules.IsImage(first.TargetPath)));
            bool video = !text && !image && MediaRules.IsVideo(first.TargetPath);
            bool archive = MediaRules.IsArchive(first.TargetPath);
            if (!text && !image && !video && !archive) return false;
            if (!FlushPendingSearch()) return true;
            List<string> selected = new List<string>();
            int skipped = 0;
            foreach (AppInfo item in apps)
            {
                bool embedded = IsEmbeddedViewerItem(item);
                bool matches = archive ? MediaRules.IsArchive(item.TargetPath)
                    : video ? MediaRules.IsVideo(item.TargetPath)
                    : text ? MediaRules.IsText(item.TargetPath)
                    : MediaRules.IsImageDocument(item.TargetPath);
                if (embedded && matches)
                    selected.Add(item.TargetPath);
                else if (keyboard || embedded) skipped++;
            }
            if (archive) OpenArchiveSequence(first, selected);
            else if (video) OpenVideoSequence(first, selected);
            else if (text) OpenTextSequence(first, selected);
            else OpenImageSequence(first, selected);
            if (skipped > 0)
                importTip.Show("另有 " + skipped + " 个项目使用其他查看器，请单独打开。",
                    archive ? (Control)archiveViewer : video ? (Control)videoPlayer : text ? (Control)textViewer : imageViewer, Dpi(16), Dpi(44), 5000);
            return true;
        }

        private static bool IsLocalViewerFile(AppInfo app)
        {
            if (app == null || app.IsFolder || string.IsNullOrEmpty(app.TargetPath)) return false;
            Uri uri;
            return !Uri.TryCreate(app.TargetPath, UriKind.Absolute, out uri) || uri.IsFile;
        }

        /// <summary>是否由应用内查看器/播放器打开。</summary>
        private bool IsEmbeddedViewerItem(AppInfo app)
        {
            return IsLocalViewerFile(app)
                && (MediaRules.IsImage(app.TargetPath)
                    || (app.IsFile && contentMode == SidebarControl.ContentMode.Website
                        && (MediaRules.IsPdf(app.TargetPath) || MediaRules.IsText(app.TargetPath) || MediaRules.IsArchive(app.TargetPath)))
                    || MediaRules.IsVideo(app.TargetPath) || MediaRules.IsAudio(app.TargetPath));
        }

        /// <summary>双击照片：在当前列表的图片序列中打开查看器。</summary>
        private void ShowImageViewer(AppInfo app)
        {
            if (!FlushPendingSearch()) return;
            OpenImageSequence(app, MediaSequence(MediaRules.IsImageDocument, false));
        }

        private void OpenImageSequence(AppInfo app, List<string> imgs)
        {
            int idx = imgs.FindIndex(delegate(string p) { return string.Equals(p, app.TargetPath, StringComparison.OrdinalIgnoreCase); });
            if (idx < 0) { imgs.Insert(0, app.TargetPath); idx = 0; }
            HideOtherViewers(imageViewer);
            grid.Visible = false;
            imageViewer.BringToFront();
            imageViewer.Open(imgs, idx);
        }

        /// <summary>退出查看器：恢复列表展示；未打开时为空操作，供设置页等场景直接调用。</summary>
        private void HideImageViewer()
        {
            bool wasVisible = imageViewer.Visible;
            imageViewer.ClosePreview();
            if (wasVisible) { SyncContentVisibility(); grid.Invalidate(); }
        }

        private void ShowTextViewer(AppInfo app)
        {
            if (!FlushPendingSearch()) return;
            OpenTextSequence(app, MediaSequence(MediaRules.IsText, false));
        }

        private void OpenTextSequence(AppInfo app, List<string> texts)
        {
            int idx = texts.FindIndex(delegate(string p) { return string.Equals(p, app.TargetPath, StringComparison.OrdinalIgnoreCase); });
            if (idx < 0) { texts.Insert(0, app.TargetPath); idx = 0; }
            HideOtherViewers(textViewer);
            grid.Visible = false;
            textViewer.BringToFront();
            textViewer.Open(texts, idx);
        }

        private void HideTextViewer()
        {
            bool wasVisible = textViewer.Visible;
            textViewer.ClosePreview();
            if (wasVisible) { SyncContentVisibility(); grid.Invalidate(); }
        }

        /// <summary>双击压缩包：在当前列表的压缩包序列中打开查看器，列出包内文件。</summary>
        private void ShowArchiveViewer(AppInfo app)
        {
            if (!FlushPendingSearch()) return;
            OpenArchiveSequence(app, MediaSequence(MediaRules.IsArchive, false));
        }

        private void OpenArchiveSequence(AppInfo app, List<string> archives)
        {
            int idx = archives.FindIndex(delegate(string p) { return string.Equals(p, app.TargetPath, StringComparison.OrdinalIgnoreCase); });
            if (idx < 0) { archives.Insert(0, app.TargetPath); idx = 0; }
            HideOtherViewers(archiveViewer);
            grid.Visible = false;
            archiveViewer.BringToFront();
            archiveViewer.Open(archives, idx);
        }

        private void HideArchiveViewer()
        {
            bool wasVisible = archiveViewer.Visible;
            archiveViewer.ClosePreview();
            if (wasVisible) { SyncContentVisibility(); grid.Invalidate(); }
        }

        private void HideOtherViewers(Control keep)
        {
            if (!object.ReferenceEquals(keep, imageViewer)) HideImageViewer();
            if (!object.ReferenceEquals(keep, textViewer)) HideTextViewer();
            if (!object.ReferenceEquals(keep, archiveViewer)) HideArchiveViewer();
            if (!object.ReferenceEquals(keep, videoPlayer)) HideVideoPlayer();
            if (!object.ReferenceEquals(keep, musicPlayer)) HideMusicPlayer();
        }

        /// <summary>双击视频：在当前列表的视频序列中打开内置播放器。</summary>
        private void ShowVideoPlayer(AppInfo app)
        {
            OpenVideoSequence(app, null);
        }

        /// <summary>
        /// 打开内置播放器：selected 非空时只在该多选序列内浏览，否则用当前页全部视频
        /// （单开一项或双击时保持原有整页切换行为）。
        /// </summary>
        private void OpenVideoSequence(AppInfo app, List<string> selected)
        {
            if (!FlushPendingSearch()) return;
            miniMusicLoadGeneration++;   // 作废旧迷你列表查询，防止回调开播音乐并关闭视频
            // 当前文件由 OnLaunch 和播放器各自校验；其它条目不在 UI 线程逐个探测，慢速网络路径也不能卡住打开
            List<string> vids = selected != null && selected.Count > 0
                ? new List<string>(selected)
                : MediaSequence(MediaRules.IsVideo, false);
            int idx = vids.FindIndex(delegate(string p) { return string.Equals(p, app.TargetPath, StringComparison.OrdinalIgnoreCase); });
            if (idx < 0)
            {
                // 搜索刚把双击项滤出列表时，仍以这个已确认存在的文件为起点，不退到外部播放器
                vids.Insert(0, app.TargetPath);
                idx = 0;
            }
            HideOtherViewers(videoPlayer);
            videoMusicRequestGeneration = musicSession == null ? 0 : musicSession.PlaybackRequestGeneration;
            grid.Visible = false;
            videoPlayer.BringToFront();
            videoPlayer.Open(vids, idx);
        }

        /// <summary>
        /// 媒体浏览序列限定当前列表，避免在集合内浏览时跳到其它分类。
        /// </summary>
        private List<string> MediaSequence(Func<string, bool> typeMatch, bool checkExists = true)
        {
            List<string> result = new List<string>();
            foreach (AppInfo a in shownApps)
            {
                if (a.IsFolder) continue;
                if (typeMatch(a.TargetPath) && (!checkExists || File.Exists(a.TargetPath)))
                    result.Add(a.TargetPath);
            }
            return result;
        }

        /// <summary>
        /// 按与主列表相同的分类/集合、搜索词和排序跨页读取媒体路径；后页不复用 UI 分页游标。
        /// 音乐播放队列用它绕开主列表每页条数的限制，图片、视频查看器仍沿用当前页序列。
        /// </summary>
        internal static List<string> CollectDatabaseMediaPaths(ConfigDatabase database, string scope, bool resources,
            bool showHidden, string keyword, bool byName, bool descending, string sortColumn,
            string[] extensions, Func<string, bool> typeMatch, bool checkExists)
        {
            List<string> result = new List<string>();
            if (database == null || typeMatch == null) return result;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CatalogPage page = null;
            do
            {
                page = database.Page(scope, resources, showHidden, keyword, 500, page, byName, descending,
                    sortColumn, extensions, scope);
                foreach (AppInfo app in page.Items)
                {
                    if (app.IsFolder || string.IsNullOrEmpty(app.TargetPath)) continue;
                    if (!typeMatch(app.TargetPath)) continue;
                    if (checkExists && !File.Exists(app.TargetPath)) continue;
                    if (seen.Add(app.TargetPath)) result.Add(app.TargetPath);
                }
            } while (page.Items.Count > 0);
            return result;
        }

        /// <summary>迷你播放器可切换的曲目列表：全部音乐 + 「音乐」下的集合，按显示路径排序。</summary>
        private List<KeyValuePair<string, string>> BuildMiniMusicLists()
        {
            List<KeyValuePair<string, string>> lists = new List<KeyValuePair<string, string>>();
            lists.Add(new KeyValuePair<string, string>("", "全部音乐"));
            List<ResourceCollection> collections = new List<ResourceCollection>();
            foreach (ResourceCollection collection in config.Collections)
                if (collection.Parent == "音乐") collections.Add(collection);
            collections.Sort(delegate(ResourceCollection a, ResourceCollection b)
            {
                return string.Compare(CollectionKeys.DisplayPath(CollectionKeys.GetKey(a)),
                    CollectionKeys.DisplayPath(CollectionKeys.GetKey(b)), StringComparison.CurrentCultureIgnoreCase);
            });
            foreach (ResourceCollection collection in collections)
            {
                string key = CollectionKeys.GetKey(collection);
                lists.Add(new KeyValuePair<string, string>(key, CollectionKeys.DisplayPath(key)));
            }
            return lists;
        }

        private MusicPlaylistPopup playlistPopup;          // 当前打开的歌单弹层：同一按钮再点一次应收起，而不是关掉重开
        private bool playlistPopupClosedByDeactivate;
        private DateTime playlistPopupClosedAt;

        /// <summary>
        /// 播放列表弹层：扁平歌曲列表 + 搜索框，顶部可切换集合。曲目在后台查询（分页读库 + 逐个确认文件存在），
        /// 点击的正是弹层展示的这份列表，下标不会错位。
        /// </summary>
        private void ShowMiniMusicCollections(Point screen)
        {
            // 弹层还开着（失焦尚未发生）：同一按钮再点就是收起
            if (playlistPopup != null && !playlistPopup.IsDisposed)
            {
                playlistPopup.Close();
                return;
            }
            // 点迷你播放器的列表按钮会让已打开的弹层先失焦关闭，同一次点击的松开又会走到这里：
            // 刚因失焦关闭就当作“收起”，不重新打开，否则筛选词和滚动位置会被清掉。
            if (playlistPopupClosedByDeactivate
                && (DateTime.UtcNow - playlistPopupClosedAt).TotalMilliseconds < 400)
            {
                playlistPopupClosedByDeactivate = false;
                return;
            }
            MusicPlaylistPopup popup = new MusicPlaylistPopup(musicSession);
            playlistPopup = popup;
            popup.FormClosed += delegate
            {
                playlistPopupClosedByDeactivate = popup.ClosedByDeactivate;
                playlistPopupClosedAt = DateTime.UtcNow;
                if (object.ReferenceEquals(playlistPopup, popup)) playlistPopup = null;
            };
            popup.SetCollections(BuildMiniMusicLists());
            popup.AnchorTo(screen);
            popup.CollectionChosen += delegate(string key) { LoadPlaylistPopup(popup, key); };
            popup.SongChosen += delegate(int index)
            {
                List<string> songs = popup.Songs;
                if (index < 0 || index >= songs.Count) return;
                miniMusic.LoadPlaylist(songs, popup.CollectionName, popup.CollectionKey, index);
            };
            popup.Show(this);
            // 恢复出来的上次集合可能已经被删掉：找不到就退回全部音乐
            string startKey = miniMusic.CollectionKey ?? string.Empty;
            if (!popup.HasCollection(startKey)) startKey = string.Empty;
            LoadPlaylistPopup(popup, startKey);
        }

        private int playlistGeneration;   // 只认最后一次播放列表查询，旧结果到达后丢弃

        /// <summary>为播放列表弹层查询一个集合的曲目：读完后换入弹层，失败时把原因显示在弹层里而不是一直停在读取中。</summary>
        private void LoadPlaylistPopup(MusicPlaylistPopup popup, string key)
        {
            string name = popup.NameOf(key);
            int generation = ++playlistGeneration;
            popup.ShowLoading(key, name);
            QueryMiniMusicSongsCore(new List<string> { key }, delegate(string done, List<string> songs)
            {
                if (popup.IsDisposed || generation != playlistGeneration) return;
                popup.SetSongs(songs);
            }, delegate(string message)
            {
                if (popup.IsDisposed || generation != playlistGeneration) return;
                popup.ShowFailed(key, name, message);
            });
        }

        private void PlayDefaultMiniMusic()
        {
            LoadMiniMusicCollection("", "全部音乐", 0);
        }

        private int miniMusicLoadGeneration;   // 只认最后一次播放请求，旧查询结果到达后丢弃

        /// <summary>后台查询曲目后开始播放；连续点击时只播放最后一次请求的列表。</summary>
        private void LoadMiniMusicCollection(string key, string name, int startIndex)
        {
            int generation = ++miniMusicLoadGeneration;
            QueryMiniMusicSongs(new List<string> { key }, delegate(string k, List<string> songs)
            {
                if (generation == miniMusicLoadGeneration) miniMusic.LoadPlaylist(songs, name, key, startIndex);
            });
        }

        private void QueryMiniMusicSongs(List<string> keys, Action<string, List<string>> loaded)
        {
            QueryMiniMusicSongsCore(keys, loaded, null);
        }

        /// <summary>
        /// 依次查询多个曲目列表（"" 为全部音乐，其余为集合键）。界面线程只做内存筛选（扫描到的条目与分类归属），
        /// 读库与 File.Exists 在后台；每个列表就绪后在界面线程回调。查询失败记日志并提示，不回调 loaded；
        /// failed 非空时再在界面线程回调一次（播放列表弹层用它显示失败原因）。
        /// </summary>
        private void QueryMiniMusicSongsCore(List<string> keys, Action<string, List<string>> loaded, Action<string> failed)
        {
            ConfigDatabase database = config.Database;
            bool showHidden = config.ShowHidden;
            Dictionary<string, List<string>> extras = new Dictionary<string, List<string>>();
            foreach (string key in keys)
            {
                List<string> extra = new List<string>();
                foreach (AppInfo app in allApps)
                    if (app != null && !app.IsFolder && MediaRules.IsAudio(app.TargetPath) && (key.Length == 0 || IsInExtraCategory(app, key)))
                        extra.Add(app.TargetPath);
                extras[key] = extra;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                foreach (string key in keys)
                {
                    List<string> songs;
                    try { songs = CollectMiniMusicSongs(database, key, showHidden, extras[key]); }
                    catch (Exception ex)
                    {
                        Paths.LogError(ex);
                        string message = ex.Message;
                        RunOnUi(delegate
                        {
                            ShowNotice("读取音乐列表失败：" + message);
                            if (failed != null) failed(message);
                        });
                        return;
                    }
                    string done = key;
                    RunOnUi(delegate { loaded(done, songs); });
                }
            });
        }

        /// <summary>收集一个曲目列表（可在后台线程调用）：库内音频按名称分页读取，再并入扫描到的条目；只保留仍存在的文件，路径去重。</summary>
        internal static List<string> CollectMiniMusicSongs(ConfigDatabase database, string key, bool showHidden, IEnumerable<string> extra)
        {
            List<string> songs = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (database != null)
            {
                for (int source = 0; source < 2; source++)
                {
                    bool resources = source == 0;
                    CatalogPage page = null;
                    do
                    {
                        page = database.Page(key.Length == 0 ? (resources ? "全部资源" : "全部软件") : key,
                            resources, showHidden, "", 500, page, true, false, null, MediaRules.AudioExt);
                        foreach (AppInfo app in page.Items)
                            if (!app.IsFolder && MediaRules.IsAudio(app.TargetPath) && File.Exists(app.TargetPath) && seen.Add(app.TargetPath)) songs.Add(app.TargetPath);
                    } while (page.Items.Count > 0);
                }
            }
            foreach (string path in extra)
                if (!string.IsNullOrEmpty(path) && !seen.Contains(path) && File.Exists(path) && seen.Add(path)) songs.Add(path);
            return songs;
        }

        private void ExpandMiniMusicPlayer(int songIndex)
        {
            if (musicSession == null) return;
            if (musicSession.HasTracks)
            {
                HideOtherViewers(musicPlayer);
                grid.Visible = false;
                musicPlayer.Visible = true;
                musicPlayer.BringToFront();
                musicPlayer.Focus();
                return;
            }
            // 还没有播放会话：后台查询集合后再展开，界面线程不逐个检查文件
            int generation = ++miniMusicLoadGeneration;
            QueryMiniMusicSongs(new List<string> { miniMusic.CollectionKey }, delegate(string key, List<string> found)
            {
                // 查询期间进入了设置页或添加页：不再展开，免得播放器盖到页面上面
                if (generation != miniMusicLoadGeneration || found.Count == 0 || musicSession == null
                    || musicSession.HasTracks || settingsOpen || addPage != null) return;
                HideOtherViewers(musicPlayer);
                grid.Visible = false;
                musicPlayer.Visible = true;
                musicPlayer.BringToFront();
                musicPlayer.Focus();
                musicSession.Open(found, Math.Max(0, Math.Min(songIndex, found.Count - 1)), 0, false);
            });
        }

        private void ShowMusicPlayer(AppInfo app)
        {
            if (!FlushPendingSearch()) return;
            int generation = ++musicOpenGeneration;
            if (config.Database == null)
            {
                OpenMusicPlayer(app, MediaSequence(MediaRules.IsAudio));
                return;
            }

            ConfigDatabase database = config.Database;
            string keyword = (search == null || search.Text == null) ? "" : search.Text.Trim().ToLowerInvariant();
            string scope = !string.IsNullOrEmpty(currentCollection) ? currentCollection : currentCategory;
            bool resources = contentMode == SidebarControl.ContentMode.Website;
            bool showHidden = config.ShowHidden;
            bool byName = listSortColumn == "name";
            bool descending = listSortColumn != null && !listSortAsc;
            string sortColumn = listSortColumn;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> songs;
                try
                {
                    songs = CollectDatabaseMediaPaths(database, scope, resources, showHidden, keyword,
                        byName, descending, sortColumn, MediaRules.AudioExt, MediaRules.IsAudio, true);
                }
                catch (Exception ex)
                {
                    Paths.LogError(ex);
                    RunOnUi(delegate
                    {
                        if (generation != musicOpenGeneration || IsDisposed || Disposing || config.Database != database) return;
                        ShowNotice("读取完整音乐列表失败，按当前页播放：" + ex.Message);
                        OpenMusicPlayer(app, MediaSequence(MediaRules.IsAudio));
                    });
                    return;
                }
                RunOnUi(delegate
                {
                    if (generation != musicOpenGeneration || IsDisposed || Disposing || config.Database != database) return;
                    OpenMusicPlayer(app, songs);
                });
            });
        }

        private void OpenMusicPlayer(AppInfo app, List<string> songs)
        {
            int songIndex = songs.FindIndex(delegate(string path)
            {
                return string.Equals(path, app.TargetPath, StringComparison.OrdinalIgnoreCase);
            });
            // 当前音频已由 OnLaunch 校验；搜索刚把它滤出列表时仍以内嵌播放器打开
            if (songIndex < 0) { songs.Insert(0, app.TargetPath); songIndex = 0; }
            HideOtherViewers(musicPlayer);
            grid.Visible = false;
            musicPlayer.Visible = true;
            musicPlayer.BringToFront();
            musicPlayer.Focus();
            musicSession.Open(songs, songIndex);
        }

        private void HideMusicPlayer()
        {
            musicOpenGeneration++;
            if (musicPlayer == null || musicPlayer.IsDisposed) return;
            bool wasVisible = musicPlayer.Visible;
            musicPlayer.Visible = false;
            if (wasVisible)
            {
                SyncContentVisibility();
                if (grid != null && !grid.IsDisposed) grid.Invalidate();
            }
            PauseMusicIfUnreachable();
        }

        /// <summary>视频开始播放：暂停音乐，保留列表和进度，看完可在迷你播放器里接着放。</summary>
        private void PauseMusicForVideo()
        {
            // 只暂停打开视频时的那轮音乐；加载期间用户新发起的音乐播放优先，迟到的视频通知不能把它暂停
            if (musicSession != null && musicSession.PlaybackRequestGeneration == videoMusicRequestGeneration)
                musicSession.Pause();
        }

        /// <summary>停止完整播放器并隐藏界面；即使播放器已经隐藏也必须释放后台会话。</summary>
        private void StopMusicPlayer()
        {
            musicOpenGeneration++;
            if (musicSession == null) return;
            // 停止会清空列表和进度：先记下停之前的状态，退出时仍按它保存
            if (musicSession.HasTracks) stoppedMusicState = MusicResumeState.Capture(musicSession, MiniMusicCollectionKey());
            musicSession.Stop();
            if (musicPlayer != null && !musicPlayer.IsDisposed && musicPlayer.Visible) musicPlayer.Visible = false;
            SyncContentVisibility();
            if (grid != null && !grid.IsDisposed) grid.Invalidate();
        }

        // 上次播放状态成功读完前不按“空状态”写回：读取未完成或读取出错（文件被占用、损坏、版本不认识）时，
        // 退出只在本次放过音乐时才保存，避免用默认值冲掉原记录
        private bool musicStateRestored;
        // 最近一次被 StopMusicPlayer 停掉前的播放状态；退出时播放器已空就按它保存
        private MusicResumeState stoppedMusicState;

        private string MiniMusicCollectionKey()
        {
            return miniMusic != null && !miniMusic.IsDisposed ? miniMusic.CollectionKey : null;
        }

        /// <summary>
        /// 后台读取上次退出时的播放状态，恢复为暂停在原位置，点播放即续播。音量、静音、播放顺序是全局设置，总是恢复；
        /// 列表只在本次还没播放过任何内容时恢复，以用户当前操作为准。
        /// </summary>
        private void RestoreMusicState()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                MusicResumeState state = null;
                bool failed = false;
                try { state = MusicResumeState.Load(MusicResumeState.FilePath); }
                catch (Exception ex) { failed = true; Paths.LogError(ex); }
                RunOnUi(delegate
                {
                    if (failed || musicSession == null) return;
                    musicStateRestored = true;
                    if (state == null) return;
                    musicSession.SetMode(state.Mode);
                    musicSession.SetVolume(state.Volume);
                    musicSession.SetMute(state.Muted);
                    if (musicSession.HasTracks || stoppedMusicState != null) return;
                    if (musicSession.Restore(state.Tracks, state.Index, state.Position, state.Duration)
                        && miniMusic != null && !miniMusic.IsDisposed)
                        miniMusic.RestoreCollectionKey(state.CollectionKey);
                });
            });
        }

        /// <summary>退出前记下播放状态；写入失败只记日志，保留上一次的记录，不影响退出。</summary>
        private void SaveMusicState()
        {
            if (musicSession == null) return;
            try
            {
                MusicResumeState state;
                if (musicSession.HasTracks) state = MusicResumeState.Capture(musicSession, MiniMusicCollectionKey());
                else if (stoppedMusicState != null)
                {
                    state = stoppedMusicState;
                    state.Mode = musicSession.Mode;
                    state.Volume = musicSession.Volume;
                    state.Muted = musicSession.Muted;
                }
                else if (musicStateRestored) state = MusicResumeState.Capture(musicSession, MiniMusicCollectionKey());
                else return;
                state.Save(MusicResumeState.FilePath);
            }
            catch (Exception ex) { Paths.LogError(ex); }
        }

        /// <summary>窄窗且未最小化、顶部没有可操作入口时暂停播放；最小化不暂停。</summary>
        private void PauseMusicIfUnreachable()
        {
            if (WindowState == FormWindowState.Minimized) return;
            if (miniMusic == null || miniMusic.IsDisposed || miniMusic.Width >= Dpi(190)) return;
            if (musicSession != null && !musicPlayer.Visible) musicSession.Pause();
        }

        /// <summary>退出播放器：先恢复全屏状态，再恢复列表展示并停止播放；未打开时为空操作。</summary>
        private void HideVideoPlayer()
        {
            if (videoPlayer == null || videoPlayer.IsDisposed) return;
            if (!videoPlayer.Visible) return;
            if (playerFullscreen) ExitVideoFullscreen();
            videoPlayer.Visible = false;   // OnVisibleChanged 内自动停止播放
            SyncContentVisibility();
            if (grid != null && !grid.IsDisposed) grid.Invalidate();
        }

        // ===== 视频播放器：全屏 =====

        /// <summary>是否处于播放器全屏（视频区铺满客户区，覆盖侧栏与顶栏）。</summary>
        private bool playerFullscreen;
        /// <summary>进入全屏前的窗体状态（还原时回到普通/最大化）。</summary>
        private Rectangle prePlayerBounds;
        private bool prePlayerMaximized;

        /// <summary>Esc/返回：全屏时先退全屏，非全屏才退出播放器（一线播放器的两级退出）。</summary>
        private void OnVideoCloseRequested()
        {
            if (playerFullscreen) ExitVideoFullscreen();
            else HideVideoPlayer();
        }

        /// <summary>切换播放器全屏（双击视频区触发，占位态由控件侧拦截）。</summary>
        private void ToggleVideoFullscreen()
        {
            if (!videoPlayer.Visible) return;
            if (!playerFullscreen) EnterVideoFullscreen();
            else ExitVideoFullscreen();
        }

        /// <summary>进入全屏：无边框窗体按屏幕整体最大化盖住任务栏，视频区铺满客户区。</summary>
        private void EnterVideoFullscreen()
        {
            prePlayerBounds = Bounds;
            prePlayerMaximized = IsFormMaximized;
            playerFullscreen = true;
            videoPlayer.Fullscreen = true;   // 先切模式：随后改尺寸时按全屏布局计算画面区
            formMaximized = false;
            WindowState = FormWindowState.Normal;
            Bounds = Screen.FromControl(this).Bounds;
            LayoutControls();
            videoPlayer.BringToFront();
        }

        /// <summary>退出全屏：恢复进入前的窗体状态与常规布局。</summary>
        private void ExitVideoFullscreen()
        {
            playerFullscreen = false;
            videoPlayer.Fullscreen = false;
            WindowState = FormWindowState.Normal;
            formMaximized = prePlayerMaximized;
            Bounds = prePlayerBounds;
            LayoutControls();
        }

        private void OnContextMenu(AppInfo app, Point screen)
        {
            MenuWindow mw = new MenuWindow(BuildContextMenu(app), 230);
            mw.Location = FixLocation(screen, mw.Size);
            mw.Show(this);
        }

        /// <summary>查看器右键：只允许操作当前查看的资源，不复用网格选中项。</summary>
        private void ShowViewerResourceMenu(Control viewer, string path, Point screen)
        {
            List<MenuWindow.MenuItem> items = BuildViewerResourceMenu(viewer, path);
            if (items == null) return;
            MenuWindow mw = new MenuWindow(items, 230);
            mw.Location = FixLocation(screen, mw.Size);
            mw.Show(this);
        }

        /// <summary>
        /// 为当前查看项构建菜单；只返回一个目标，网格多选不参与。
        /// 外部删除先关闭查看器并重扫；记录清理复用移出检测，连续两次确认缺失后才执行。
        /// </summary>
        private List<MenuWindow.MenuItem> BuildViewerResourceMenu(Control viewer, string path)
        {
            if (IsDisposed || viewer == null || viewer.IsDisposed) return null;
            AppInfo app = FindShownAppByPath(path);
            if (app == null)
            {
                CloseViewer(viewer);
                return null;
            }
            if (IsMissingLocalResource(path))
            {
                CloseViewer(viewer);
                WatchMissingViewerResource(app);
                StartScan(false);
                return null;
            }

            List<AppInfo> targets = new List<AppInfo>();
            targets.Add(app);
            Action reopen = null;
            if (viewer == archiveViewer) reopen = delegate { archiveViewer.ReloadCurrent(path); };
            List<MenuWindow.MenuItem> items = BuildContextMenu(app, targets, reopen);
            WrapViewerMenuItems(items, path, viewer, new HashSet<MenuWindow.MenuItem>());
            return items;
        }

        /// <summary>
        /// 文件已移走且父目录仍可访问时，按拖出检测的保守节奏观察；连续两次缺失才清记录。
        /// 文件恢复、移动盘/网络断开或父目录无权限时均不清理。
        /// </summary>
        private void WatchMissingViewerResource(AppInfo app)
        {
            if (app == null || string.IsNullOrEmpty(app.TargetPath) || !SourceMovedAway(app.TargetPath)) return;
            if (config.AddedItems.ByPath(app.TargetPath).Count == 0) return;
            WatchMoveOut(new List<AppInfo> { app }, DateTime.Now + MoveOutWatchTime);
            BeginInvoke((Action)CheckMoveOuts);
        }

        private AppInfo FindShownAppByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            for (int i = 0; i < shownApps.Count; i++)
            {
                AppInfo app = shownApps[i];
                if (app != null && string.Equals(app.TargetPath, path, StringComparison.OrdinalIgnoreCase))
                    return app;
            }
            return null;
        }

        private static bool IsMissingLocalResource(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            Uri uri;
            if (Uri.TryCreate(path, UriKind.Absolute, out uri) && !uri.IsFile) return false;
            return !File.Exists(path) && !Directory.Exists(path);
        }

        private void CloseViewer(Control viewer)
        {
            if (object.ReferenceEquals(viewer, imageViewer)) HideImageViewer();
            else if (object.ReferenceEquals(viewer, textViewer)) HideTextViewer();
            else if (object.ReferenceEquals(viewer, archiveViewer)) HideArchiveViewer();
            else if (object.ReferenceEquals(viewer, videoPlayer)) HideVideoPlayer();
        }

        private static string ViewerCurrentPath(Control viewer)
        {
            ImageViewerControl image = viewer as ImageViewerControl;
            if (image != null) return image.CurrentPath;
            TextViewerControl text = viewer as TextViewerControl;
            if (text != null) return text.CurrentPath;
            ArchiveViewerControl archive = viewer as ArchiveViewerControl;
            if (archive != null) return archive.CurrentPath;
            VideoPlayerControl video = viewer as VideoPlayerControl;
            return video == null ? null : video.CurrentPath;
        }

        /// <summary>
        /// MenuWindow 会先关闭菜单再执行动作，因此不能用 FormClosed 做事后检查；
        /// 这里递归包装所有静态/延迟子菜单动作，在执行后按路径与列表归属决定是否关闭查看器。
        /// </summary>
        private void WrapViewerMenuItems(List<MenuWindow.MenuItem> items, string path,
            Control viewer, HashSet<MenuWindow.MenuItem> wrapped)
        {
            if (items == null) return;
            for (int i = 0; i < items.Count; i++)
            {
                MenuWindow.MenuItem item = items[i];
                if (item == null || !wrapped.Add(item)) continue;
                if (item.Action != null) item.Action = WrapViewerMenuAction(item.Action, path, viewer);
                if (item.DoubleClickAction != null)
                    item.DoubleClickAction = WrapViewerMenuAction(item.DoubleClickAction, path, viewer);
                if (item.SubItemsFactory != null)
                {
                    Func<List<MenuWindow.MenuItem>> factory = item.SubItemsFactory;
                    item.SubItemsFactory = delegate
                    {
                        List<MenuWindow.MenuItem> subItems = factory();
                        WrapViewerMenuItems(subItems, path, viewer, wrapped);
                        return subItems;
                    };
                }
                if (item.SubItems != null) WrapViewerMenuItems(item.SubItems, path, viewer, wrapped);
            }
        }

        private Action WrapViewerMenuAction(Action action, string path, Control viewer)
        {
            return delegate
            {
                try { action(); }
                finally
                {
                    if (!object.ReferenceEquals(viewer, null) && !viewer.IsDisposed && viewer.Visible
                        && string.Equals(ViewerCurrentPath(viewer), path, StringComparison.OrdinalIgnoreCase)
                        && (IsMissingLocalResource(path) || FindShownAppByPath(path) == null))
                        CloseViewer(viewer);
                }
            };
        }

        /// <summary>
        /// 删除/磁盘改名等会破坏当前文本路径的动作，必须在动作前完成保存或取消；
        /// 不能等 RefreshGrid 关闭查看器时再处理，否则会在路径已失效后弹出另存为。
        /// </summary>
        private bool ConfirmTextViewerMutation(string path)
        {
            if (textViewer == null || textViewer.IsDisposed || !textViewer.Visible) return true;
            if (!string.Equals(textViewer.CurrentPath, path, StringComparison.OrdinalIgnoreCase)) return true;
            return textViewer.ConfirmLeave(false);
        }

        // 只有磁盘操作已成功才落实“放弃修改”，失败或回滚仍可在原文档继续保存。
        private void CompleteTextViewerMutation(string path)
        {
            if (textViewer == null || textViewer.IsDisposed || !textViewer.Visible) return;
            if (!string.Equals(textViewer.CurrentPath, path, StringComparison.OrdinalIgnoreCase)) return;
            textViewer.MarkClean();
            HideTextViewer();
        }

        private bool ConfirmTextViewerMutation(List<AppInfo> apps)
        {
            if (textViewer == null || textViewer.IsDisposed || !textViewer.Visible) return true;
            string current = textViewer.CurrentPath;
            if (apps == null || string.IsNullOrEmpty(current)) return true;
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo app = apps[i];
                if (app != null && string.Equals(app.TargetPath, current, StringComparison.OrdinalIgnoreCase))
                    return textViewer.ConfirmLeave(false);
            }
            return true;
        }

        private List<MenuWindow.MenuItem> BuildContextMenu(AppInfo app)
        {
            return BuildContextMenu(app, MenuTargets(app));
        }

        private List<MenuWindow.MenuItem> BuildContextMenu(AppInfo app, List<AppInfo> targets)
        {
            return BuildContextMenu(app, targets, null);
        }

        private List<MenuWindow.MenuItem> BuildContextMenu(AppInfo app, List<AppInfo> targets, Action reopen)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            bool website = contentMode == SidebarControl.ContentMode.Website;
            bool readOnly = IsReadOnlyCategory(currentCategory);
            if (targets == null || targets.Count == 0)
            {
                targets = new List<AppInfo>();
                if (app != null) targets.Add(app);
            }
            bool multi = targets.Count > 1;

            if (multi)
            {
                // 多选：按当前模式生成批量菜单，避免开发工具等软件分类仍显示单项操作
                if (website)
                    BuildResourceMultiMenu(items, app, targets, readOnly);
                else
                    BuildSoftwareMultiMenu(items, app, targets, readOnly);
            }
            else if (readOnly)
            {
                // 与双击一致：图片/视频走应用内查看器与播放器，其余交给系统启动
                items.Add(MkMenu("打开", reopen ?? delegate { OnLaunch(app); }));
                items.Add(MkMenu("打开所在位置", delegate { Launcher.OpenFileLocation(app); }));
                items.Add(MkSep());
                AddCopyFilesMenu(items, targets);
                items.Add(MkMenu("复制名称", delegate { CopyText(app.Name); }));
                items.Add(MkMenu("复制路径", delegate { CopyText(app.TargetPath); }));
                items.Add(MkSep());
                // 只读全集分类：以「加入」方式把条目多归属到其它分类（原归属与「全部」中的条目均不变）
                items.Add(MkSubMenu(website ? "添加到分类" : "添加到默认分类", website ? BuildResourceAddItems(app) : BuildAddCategoryItems(app, false)));
                if (!website)
                    items.Add(MkSubMenu("添加到自定义", BuildAddCategoryItems(app, true)));
                AddDeleteMenu(items, app);
            }
            else
            {
                if (app.IsFile)
                {
                    // 文件/文件夹条目：打开自身 + 定位（媒体文件与双击一致，走应用内查看器/播放器）
                    items.Add(MkMenu(app.IsFolder ? "打开文件夹" : "打开文件", reopen ?? delegate { OnLaunch(app); }));
                    items.Add(MkMenu("打开所在位置", delegate { Launcher.OpenFileLocation(app); }));
                    // 用户添加的条目可改名
                    if (FindAddedEntry(app.TargetPath, currentCategory) >= 0 || IsAddedAnywhere(app.TargetPath))
                    {
                        items.Add(MkMenu("重命名…", delegate { RenameAddedEntry(app); }));
                    }
                }
                else
                {
                    items.Add(MkMenu("打开", delegate { Launcher.Launch(app); }));
                    items.Add(MkMenu("打开安装目录", delegate { Launcher.OpenInstallDirectory(app); }));
                    items.Add(MkMenu("打开文件", delegate { Launcher.OpenFile(app); }));
                    items.Add(MkMenu("打开所在位置", delegate { Launcher.OpenFileLocation(app); }));
                }
                items.Add(MkSep());
                // 高频且低风险：复制与隐藏放在分类维护之前
                AddCopyFilesMenu(items, targets);
                items.Add(MkMenu("复制名称", delegate { CopyText(app.Name); }));
                items.Add(MkMenu("复制路径", delegate { CopyText(app.TargetPath); }));
                if (app.IsHidden)
                    items.Add(MkMenu("取消隐藏", delegate { SetHidden(app, false); }));
                else
                    items.Add(MkMenu("隐藏", delegate { SetHidden(app, true); }));
                items.Add(MkSep());
                if (website)
                {
                    // 资源条目：仅资源分类相关操作（硬移动到资源分类），不涉及常用/软件自定义分类
                    items.Add(MkSubMenu("移动到分类", BuildMoveResourceItems(app)));
                    // 加入集合：相簿式多归属分组，不搬文件（多选时整批加入）
                    if (CanEditCategory(currentCategory))
                        items.Add(MkSubMenu("添加到集合", BuildJoinCollectionItems(targets)));
                }
                else
                {
                    if (app.IsFavorite)
                        items.Add(MkMenu("从常用移除", delegate { ToggleFavorite(app, false); }));
                    else
                        items.Add(MkMenu("添加到常用", delegate { ToggleFavorite(app, true); }));
                    items.Add(MkSubMenu("添加到默认分类", BuildAddCategoryItems(app, false)));
                    items.Add(MkSubMenu("添加到自定义", BuildAddCustomItems(app)));
                }
                if (RemovableFromCurrent(new List<AppInfo> { app }).Count > 0)
                    items.Add(MkMenu("从「" + currentCategory + "」移除", delegate { RemoveFromCategory(app); }));
                // 集合视图内（含当前文件夹内搜索）：移出仅解除集合归属，文件保留在父分类
                if (currentCollection != null)
                {
                    items.Add(MkMenu("从集合移除", delegate { RemoveItemsFromCategory(targets, currentCollection); }));
                }
                if (!website && InCustom(app))
                    items.Add(MkMenu("从自定义移除", delegate { RemoveFromCustom(app); }));
                bool uninstall = !website && !string.IsNullOrEmpty(app.UninstallString);
                bool deletable = CanDeleteEntryDisk(app);
                if (uninstall || deletable) items.Add(MkSep());
                if (uninstall)
                {
                    items.Add(MkMenu("卸载", delegate { Launcher.Uninstall(app); }));
                }
                if (deletable) AddDeleteMenu(items, app);   // 文档/目录条目可直接删除（进回收站）
            }

            if (!multi)
            {
                items.Add(MkSep());
                items.Add(MkMenu("属性…", delegate { PropertiesDialog.Show(app, GetCategoryText(app)); }));
            }
            return items;
        }

        /// <summary>
        /// 资源多选右键菜单：对齐资源管理器的多选语义——动作作用于整批选中项，
        /// 仅支持单条的动作（打开所在位置/改名/属性）隐藏或置灰，破坏性操作在确认框中提示数量。
        /// </summary>
        private void BuildResourceMultiMenu(List<MenuWindow.MenuItem> items, AppInfo clicked,
            List<AppInfo> targets, bool readOnly)
        {
            // 顶部标明批量范围，避免与单条菜单混淆（菜单项本身沿用系统习惯文案）
            items.Add(MkDisabledMenu("已选择 " + targets.Count + " 个项目"));
            items.Add(MkSep());
            items.Add(MkMenu("打开", delegate { OpenItems(targets, clicked); }));

            if (readOnly)
            {
                items.Add(MkSep());
                AddCopyFilesMenu(items, targets);
                items.Add(MkMenu("复制名称", delegate { CopyText(JoinNames(targets)); }));
                items.Add(MkMenu("复制路径", delegate { CopyText(JoinPaths(targets)); }));
                items.Add(MkSep());
                // 只读全集分类：以「加入」方式多归属到资源分类
                items.Add(MkSubMenu("添加到分类", BuildResourceAddItems(targets)));
                if (AnyDeletableEntry(targets))
                    items.Add(MkMenu("删除", delegate { ConfirmDeleteEntriesDisk(targets); }));
                return;
            }

            items.Add(MkSep());
            AddCopyFilesMenu(items, targets);
            items.Add(MkMenu("复制名称", delegate { CopyText(JoinNames(targets)); }));
            items.Add(MkMenu("复制路径", delegate { CopyText(JoinPaths(targets)); }));
            if (AllHidden(targets))
                items.Add(MkMenu("取消隐藏", delegate { SetHidden(targets, false); }));
            else
                items.Add(MkMenu("隐藏", delegate { SetHidden(targets, true); }));

            items.Add(MkSep());
            // 改名仅支持单条：保留菜单项并置灰（与资源管理器一致），避免误以为可批量改名
            MenuWindow.MenuItem rename = MkMenu("重命名…", null);
            rename.Disabled = true;
            items.Add(rename);
            items.Add(MkSubMenu("移动到分类", BuildMoveResourceItems(targets)));
            if (CanEditCategory(currentCategory))
                items.Add(MkSubMenu("添加到集合", BuildJoinCollectionItems(targets)));
            List<AppInfo> removable = RemovableFromCurrent(targets);
            if (removable.Count > 0)
                items.Add(MkMenu("从「" + currentCategory + "」移除",
                    delegate { RemoveTargetsFromCategory(removable, currentCategory); }));
            if (currentCollection != null)
                items.Add(MkMenu("从集合移除", delegate { RemoveItemsFromCategory(targets, currentCollection); }));

            if (AnyDeletableEntry(targets))
            {
                items.Add(MkSep());
                items.Add(MkMenu("删除", delegate { ConfirmDeleteEntriesDisk(targets); }));
            }
        }

        /// <summary>
        /// 软件/文件模式的多选菜单：所有可执行动作都绑定整批目标，单条专属动作不再混入多选菜单。
        /// 只读总分类保留“加入分类”，可编辑分类增加收藏、隐藏和批量移除。
        /// </summary>
        private void BuildSoftwareMultiMenu(List<MenuWindow.MenuItem> items, AppInfo clicked,
            List<AppInfo> targets, bool readOnly)
        {
            items.Add(MkDisabledMenu("已选择 " + targets.Count + " 个项目"));
            items.Add(MkSep());
            items.Add(MkMenu("打开", delegate { OpenItems(targets, clicked); }));

            if (readOnly)
            {
                items.Add(MkSep());
                AddCopyFilesMenu(items, targets);
                items.Add(MkMenu("复制名称", delegate { CopyText(JoinNames(targets)); }));
                items.Add(MkMenu("复制路径", delegate { CopyText(JoinPaths(targets)); }));
                items.Add(MkSep());
                items.Add(MkSubMenu("添加到默认分类", BuildAddCategoryItems(targets, false)));
                if (AnyDeletableEntry(targets))
                {
                    items.Add(MkSep());
                    items.Add(MkMenu("删除", delegate { ConfirmDeleteEntriesDisk(targets); }));
                }
                return;
            }

            items.Add(MkSep());
            AddCopyFilesMenu(items, targets);
            items.Add(MkMenu("复制名称", delegate { CopyText(JoinNames(targets)); }));
            items.Add(MkMenu("复制路径", delegate { CopyText(JoinPaths(targets)); }));
            items.Add(MkMenu(AllHidden(targets) ? "取消隐藏" : "隐藏",
                delegate { SetHidden(targets, !AllHidden(targets)); }));

            items.Add(MkSep());
            bool allFavorite = AllFavorite(targets);
            items.Add(MkMenu(allFavorite ? "从常用移除" : "添加到常用",
                delegate { ToggleFavorite(targets, !allFavorite); }));
            items.Add(MkSubMenu("添加到默认分类", BuildAddCategoryItems(targets, false)));
            items.Add(MkSubMenu("添加到自定义", BuildAddCustomItems(targets)));
            List<AppInfo> removable = RemovableFromCurrent(targets);
            if (removable.Count > 0)
                items.Add(MkMenu("从「" + currentCategory + "」移除",
                    delegate { RemoveTargetsFromCategory(removable, currentCategory); }));
            if (AnyInCustom(targets))
                items.Add(MkMenu("从自定义移除", delegate { RemoveFromCustom(targets); }));
            if (AnyDeletableEntry(targets))
            {
                items.Add(MkSep());
                items.Add(MkMenu("删除", delegate { ConfirmDeleteEntriesDisk(targets); }));
            }
        }

        /// <summary>
        /// 计算自绘菜单/弹窗的落点：优先限制在窗口客户区内（避免溢出窗口边框），
        /// 若菜单比窗口还大则退化为限制在屏幕工作区内。
        /// </summary>
        private Point FixLocation(Point p, Size sz)
        {
            Rectangle form = RectangleToScreen(ClientRectangle);
            Rectangle sc = Screen.GetWorkingArea(p);
            int minX = form.Left + 8, minY = form.Top + 8;
            int maxX = form.Right - 8, maxY = form.Bottom - 8;
            if (sz.Width > maxX - minX || sz.Height > maxY - minY)
            {
                // 窗口装不下：退回屏幕范围
                minX = Math.Max(minX, sc.Left + 8);
                minY = Math.Max(minY, sc.Top + 8);
                maxX = Math.Min(maxX, sc.Right - 8);
                maxY = Math.Min(maxY, sc.Bottom - 8);
            }
            int x = p.X, y = p.Y;
            if (x + sz.Width > maxX) x = maxX - sz.Width;
            if (y + sz.Height > maxY) y = maxY - sz.Height;
            if (x < minX) x = minX;
            if (y < minY) y = minY;
            return new Point(x, y);
        }

        /// <summary>右键操作目标：条目被多选且选中数大于 1 时返回整批选中项，否则仅当前条目。</summary>
        private List<AppInfo> MenuTargets(AppInfo clicked)
        {
            List<AppInfo> sel = grid.SelectedApps;
            if (sel.Count > 1)
            {
                for (int i = 0; i < sel.Count; i++)
                    if (object.ReferenceEquals(sel[i], clicked)) return sel;
            }
            List<AppInfo> one = new List<AppInfo>();
            one.Add(clicked);
            return one;
        }

        private static MenuWindow.MenuItem MkMenu(string text, Action action)
        {
            MenuWindow.MenuItem m = new MenuWindow.MenuItem();
            m.Text = text; m.Action = action;
            return m;
        }

        private static MenuWindow.MenuItem MkSep()
        {
            MenuWindow.MenuItem m = new MenuWindow.MenuItem();
            m.Separator = true;
            return m;
        }

        /// <summary>构造父项菜单：悬停即在右侧展开级联子菜单（父项本身不执行动作）。</summary>
        private static MenuWindow.MenuItem MkSubMenu(string text, List<MenuWindow.MenuItem> subs)
        {
            MenuWindow.MenuItem m = MkMenu(text, null);
            m.SubItems = subs;
            return m;
        }

        // ===== 分类与配置动作 =====

        private void ToggleFavorite(AppInfo app, bool on)
        {
            app.IsFavorite = on;
            if (on) { if (!config.Favorites.Contains(app.Key)) config.Favorites.Add(app.Key); }
            else { config.Favorites.Remove(app.Key); config.Favorites.Remove("af:" + Scanner.NormalizeEntryName(app.Name)); }
            config.Save();
            RefreshGrid();
        }

        private void ToggleFavorite(List<AppInfo> apps, bool on)
        {
            if (apps == null || apps.Count == 0) return;
            bool changed = false;
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo app = apps[i];
                if (app == null || app.IsFavorite == on) continue;
                app.IsFavorite = on;
                if (on)
                {
                    if (!config.Favorites.Contains(app.Key)) config.Favorites.Add(app.Key);
                }
                else
                {
                    config.Favorites.Remove(app.Key);
                    config.Favorites.Remove("af:" + Scanner.NormalizeEntryName(app.Name));
                }
                changed = true;
            }
            if (!changed) return;
            config.Save();
            RefreshGrid();
        }

        private static bool AllFavorite(List<AppInfo> apps)
        {
            if (apps == null || apps.Count == 0) return false;
            for (int i = 0; i < apps.Count; i++)
                if (apps[i] != null && !apps[i].IsFavorite) return false;
            return true;
        }

        private void SetHidden(AppInfo app, bool on)
        {
            if (app == null) return;
            List<AppInfo> one = new List<AppInfo>();
            one.Add(app);
            SetHidden(one, on);
        }

        /// <summary>批量隐藏/取消隐藏：一次落盘与刷新，避免逐项重复刷新。</summary>
        private void SetHidden(List<AppInfo> apps, bool on)
        {
            if (apps == null || apps.Count == 0) return;
            bool changed = false;
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo a = apps[i];
                if (a == null || a.IsHidden == on) continue;
                a.IsHidden = on;
                if (on) { if (!config.Hidden.Contains(a.Key)) config.Hidden.Add(a.Key); }
                else { config.Hidden.Remove(a.Key); config.Hidden.Remove("af:" + Scanner.NormalizeEntryName(a.Name)); }
                changed = true;
            }
            if (!changed) return;
            config.Save();
            RefreshGrid();
        }

        /// <summary>选中项是否全部处于隐藏状态（用于多选菜单显示「隐藏」或「取消隐藏」）。</summary>
        private static bool AllHidden(List<AppInfo> apps)
        {
            if (apps == null || apps.Count == 0) return false;
            for (int i = 0; i < apps.Count; i++)
                if (apps[i] != null && !apps[i].IsHidden) return false;
            return true;
        }

        private bool InCustom(AppInfo app)
        {
            // 在当前自定义分类中看菜单时，只判断该分类；在「全部/搜索」等聚合视图中判断任意自定义归属
            if (config.CustomCategories.Contains(currentCategory)) return InCustomCategory(app, currentCategory);
            if (app == null) return false;
            string ov;
            if (config.CategoryOverride.TryGetValue(app.Key, out ov) && config.CustomCategories.Contains(ov)) return true;
            List<string> extra;
            if (!string.IsNullOrEmpty(app.Key) && config.ItemCategories.TryGetValue(app.Key, out extra))
                for (int i = 0; i < extra.Count; i++)
                    if (config.CustomCategories.Contains(extra[i])) return true;
            return false;
        }

        private bool InCustomCategory(AppInfo app, string category)
        {
            if (app == null || string.IsNullOrEmpty(category)) return false;
            string ov;
            if (config.CategoryOverride.TryGetValue(app.Key, out ov) && ov == category) return true;
            List<string> extra;
            return !string.IsNullOrEmpty(app.Key) && config.ItemCategories.TryGetValue(app.Key, out extra) && extra.Contains(category);
        }

        private bool AnyInCustom(List<AppInfo> apps)
        {
            if (apps == null) return false;
            for (int i = 0; i < apps.Count; i++)
                if (apps[i] != null && InCustom(apps[i])) return true;
            return false;
        }

        /// <summary>资源条目「移动到分类」的级联子项（单条）。</summary>
        private List<MenuWindow.MenuItem> BuildMoveResourceItems(AppInfo app)
        {
            List<AppInfo> one = new List<AppInfo>();
            if (app != null) one.Add(app);
            return BuildMoveResourceItems(one);
        }

        /// <summary>
        /// 资源条目「移动到分类」的级联子项：内置资源分类 + 自定义资源分类（硬归属）。
        /// 目标分类须与全部选中项类型相符且至少有一项尚未归属，否则置灰。
        /// </summary>
        private List<MenuWindow.MenuItem> BuildMoveResourceItems(List<AppInfo> targets)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            for (int i = 0; i < CategoryRules.ResourceBuiltIn.Length; i++)
            {
                string c = CategoryRules.ResourceBuiltIn[i];
                MenuWindow.MenuItem m = MkMenu(c, MakeSetCat(targets, c));
                m.Disabled = !CanMoveTargetsTo(targets, c);
                items.Add(m);
            }
            if (config.ResourceCategories.Count > 0) items.Add(MkSep());
            for (int i = 0; i < config.ResourceCategories.Count; i++)
            {
                string c = config.ResourceCategories[i];
                MenuWindow.MenuItem m = MkMenu(c, MakeSetCat(targets, c));
                m.Disabled = !CanMoveTargetsTo(targets, c);
                items.Add(m);
            }
            return items;
        }

        /// <summary>
        /// 批量移动目标判定：全部条目类型都符合目标分类（含自定义分类不限类型），
        /// 且至少一项尚未归属该分类（全部已在该分类时置灰，避免无效点击）。
        /// </summary>
        private static bool CanMoveTargetsTo(List<AppInfo> targets, string category)
        {
            if (targets == null || targets.Count == 0) return false;
            bool anyPending = false;
            for (int i = 0; i < targets.Count; i++)
            {
                AppInfo a = targets[i];
                if (a == null) continue;
                if (!MediaRules.FitsCategory(category, a.TargetPath, a.IsFolder)) return false;
                if (!string.Equals(a.Category, category, StringComparison.OrdinalIgnoreCase))
                    anyPending = true;
            }
            return anyPending;
        }

        /// <summary>「全部资源」条目的「加入分类」级联子项（单条）。</summary>
        private List<MenuWindow.MenuItem> BuildResourceAddItems(AppInfo app)
        {
            List<AppInfo> one = new List<AppInfo>();
            if (app != null) one.Add(app);
            return BuildResourceAddItems(one);
        }

        /// <summary>「全部资源」条目的「加入分类」级联子项：资源分类（多归属），已加入或类型不符的置灰。</summary>
        private List<MenuWindow.MenuItem> BuildResourceAddItems(List<AppInfo> targets)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            for (int i = 0; i < CategoryRules.ResourceBuiltIn.Length; i++)
                items.Add(MkAddResourceCatMenu(targets, CategoryRules.ResourceBuiltIn[i]));
            if (config.ResourceCategories.Count > 0) items.Add(MkSep());
            for (int i = 0; i < config.ResourceCategories.Count; i++)
                items.Add(MkAddResourceCatMenu(targets, config.ResourceCategories[i]));
            return items;
        }

        /// <summary>构造资源「加入分类」菜单项：整批都已属于该分类或类型不符时置灰。</summary>
        private MenuWindow.MenuItem MkAddResourceCatMenu(List<AppInfo> targets, string category)
        {
            MenuWindow.MenuItem m = MkMenu(category, delegate { AddItemsToCategory(targets, category); });
            m.Disabled = !CanAddTargetsTo(targets, category);
            return m;
        }

        /// <summary>批量「加入分类」判定：至少有一项尚未归属且类型符合目标分类。</summary>
        private bool CanAddTargetsTo(List<AppInfo> targets, string category)
        {
            if (targets == null || targets.Count == 0) return false;
            for (int i = 0; i < targets.Count; i++)
            {
                AppInfo a = targets[i];
                if (a == null) continue;
                if (InCategory(a, category)) continue;
                if (!FitsTargetCategory(a, category)) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 硬归属：写入分类覆盖，并清除该条目的额外归属（拖放「加入分类」的结果）。
        /// InCategory 中额外归属先于分类覆盖命中，若不清除，条目会仍留在原分类，
        /// 表现为「操作后没有任何变化」。
        /// </summary>
        private void SetHardCategory(AppInfo app, string category)
        {
            SetHardCategory(app, category, currentCategory);
        }

        /// <summary>
        /// source：从哪个分类移出（当前浏览的分类、剪切时所在的分类）。只移除来源分类和原主分类的额外归属，
        /// 其他分类的额外归属与集合关系（col:）保留——集合在条目移回父分类后可以恢复。
        /// </summary>
        private void SetHardCategory(AppInfo app, string category, string source)
        {
            SetCategoryExcluded(app, category, false);
            string previous = app.Category;
            config.CategoryOverride[app.Key] = category;
            List<string> extra;
            if (config.ItemCategories.TryGetValue(app.Key, out extra))
            {
                foreach (string from in new string[] { source, previous })
                    if (!string.IsNullOrEmpty(from) && from != category
                        && !IsReadOnlyCategory(from) && !CollectionKeys.IsCollectionKey(from))
                        extra.Remove(from);
                if (extra.Count == 0) config.ItemCategories.Remove(app.Key);
            }
            app.Category = category;
        }

        /// <summary>批量硬归属：逐项写入分类覆盖后统一落盘刷新。</summary>
        private void SetHardCategory(List<AppInfo> apps, string cat)
        {
            SetHardCategory(apps, cat, currentCategory);
        }

        private void SetHardCategory(List<AppInfo> apps, string cat, string source)
        {
            if (apps == null || apps.Count == 0) return;
            for (int i = 0; i < apps.Count; i++)
                if (apps[i] != null) SetHardCategory(apps[i], cat, source);
            config.Save();
            RefreshGrid();
        }

        /// <summary>「移动到分类」批量级联子项的动作构造。</summary>
        private Action MakeSetCat(List<AppInfo> apps, string cat)
        {
            return delegate { SetHardCategory(apps, cat); };
        }

        /// <summary>
        /// 「添加到自定义」的级联子项：列出已有自定义分类（点击即「加入」，多归属，
        /// 原分类与存储位置均不变——与「添加到常用」语义一致），末尾附「新建自定义分类…」
        /// 走输入框新建。条目已在的自定义分类置灰，避免无效点击。
        /// </summary>
        private List<MenuWindow.MenuItem> BuildAddCustomItems(AppInfo app)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            for (int i = 0; i < config.CustomCategories.Count; i++)
                items.Add(MkAddCatMenu(app, config.CustomCategories[i]));
            if (items.Count == 0) items.Add(MkDisabledMenu("（暂无自定义分类）"));
            items.Add(MkSep());
            items.Add(MkMenu("新建自定义分类…", delegate { AddToCustom(app); }));
            return items;
        }

        private List<MenuWindow.MenuItem> BuildAddCustomItems(List<AppInfo> apps)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            for (int i = 0; i < config.CustomCategories.Count; i++)
                items.Add(MkAddCatMenu(apps, config.CustomCategories[i]));
            if (items.Count == 0) items.Add(MkDisabledMenu("（暂无自定义分类）"));
            items.Add(MkSep());
            items.Add(MkMenu("新建自定义分类…", delegate { AddToCustom(apps); }));
            return items;
        }

        /// <summary>
        /// 「添加到默认分类」级联子项：保留原归属，可加入多个分类；已加入的分类置灰。
        /// customOnly=true 时仅列出自定义分类。
        /// </summary>
        private List<MenuWindow.MenuItem> BuildAddCategoryItems(AppInfo app, bool customOnly)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            if (customOnly)
            {
                for (int i = 0; i < config.CustomCategories.Count; i++)
                    items.Add(MkAddCatMenu(app, config.CustomCategories[i]));
                if (items.Count == 0) items.Add(MkDisabledMenu("（暂无自定义分类）"));
            }
            else
            {
                items.Add(MkAddCatMenu(app, QuickCenter));
                items.Add(MkSep());
                for (int i = 0; i < CategoryRules.BuiltIn.Length; i++)
                    items.Add(MkAddCatMenu(app, CategoryRules.BuiltIn[i]));
            }
            return items;
        }

        private List<MenuWindow.MenuItem> BuildAddCategoryItems(List<AppInfo> apps, bool customOnly)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            if (customOnly)
            {
                for (int i = 0; i < config.CustomCategories.Count; i++)
                    items.Add(MkAddCatMenu(apps, config.CustomCategories[i]));
                if (items.Count == 0) items.Add(MkDisabledMenu("（暂无自定义分类）"));
            }
            else
            {
                items.Add(MkAddCatMenu(apps, QuickCenter));
                items.Add(MkSep());
                for (int i = 0; i < CategoryRules.BuiltIn.Length; i++)
                    items.Add(MkAddCatMenu(apps, CategoryRules.BuiltIn[i]));
            }
            return items;
        }

        /// <summary>构造「加入分类」菜单项：条目已属于该分类时置灰，避免点击无效果。</summary>
        private MenuWindow.MenuItem MkAddCatMenu(AppInfo app, string category)
        {
            MenuWindow.MenuItem m = MkMenu(category, delegate { AddItemToCategory(app, category); });
            m.Disabled = InCategory(app, category) || !FitsTargetCategory(app, category);
            return m;
        }

        private MenuWindow.MenuItem MkAddCatMenu(List<AppInfo> apps, string category)
        {
            MenuWindow.MenuItem m = MkMenu(category, delegate { AddItemsToCategory(apps, category); });
            m.Disabled = !CanAddTargetsTo(apps, category);
            return m;
        }

        /// <summary>
        /// 资源条目能否归入该内置分类：本地文件按分类类型约束（照片只收图片……）。
        /// </summary>
        private bool CanJoinResourceCategory(AppInfo app, string category)
        {
            if (app == null) return false;
            // 集合成员须属于父分类，且类型符合父分类约束
            if (!InCategory(app, category)) return false;
            return MediaRules.FitsCategory(category, app.TargetPath, app.IsFolder);
        }

        /// <summary>
        /// 加入/移动到分类时的类型约束：只在资源页生效。软件页的自定义分类可以与资源分类同名
        /// （如「音乐」），软件、快捷方式不受资源类型限制。
        /// </summary>
        private bool FitsTargetCategory(AppInfo app, string category)
        {
            return contentMode != SidebarControl.ContentMode.Website
                || MediaRules.FitsCategory(category, app.TargetPath, app.IsFolder);
        }

        /// <summary>构造置灰（不可点）菜单项，用作空态提示。</summary>
        private static MenuWindow.MenuItem MkDisabledMenu(string text)
        {
            MenuWindow.MenuItem m = MkMenu(text, null);
            m.Disabled = true;
            return m;
        }

        /// <summary>「新建自定义分类…」：新建后把条目「加入」该分类（多归属，保留原分类）。</summary>
        private void AddToCustom(AppInfo app)
        {
            CategoryEditDialog.Result edit = CategoryEditDialog.Show(
                "添加到自定义", "分类名称", null, CategoryIconKind.Folder);
            if (edit == null) return;
            string name = (edit.Name ?? string.Empty).Trim();
            string error = CategoryNameError(name, false, null);
            if (error != null)
            {
                MessageDialog.Show(error, "添加到自定义", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            EnsureCustomCategory(name, edit.Icon);
            AddItemToCategory(app, name);
            RebuildSidebar();
            RefreshGrid();
        }

        private void AddToCustom(List<AppInfo> apps)
        {
            if (apps == null || apps.Count == 0) return;
            CategoryEditDialog.Result edit = CategoryEditDialog.Show(
                "添加到自定义", "分类名称", null, CategoryIconKind.Folder);
            if (edit == null) return;
            string name = (edit.Name ?? string.Empty).Trim();
            string error = CategoryNameError(name, false, null);
            if (error != null)
            {
                MessageDialog.Show(error, "添加到自定义", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            EnsureCustomCategory(name, edit.Icon);
            RebuildSidebar();
            AddItemsToCategory(apps, name);
        }

        /// <summary>确保自定义分类存在；已存在时保留原图标，避免「添加到自定义」静默覆盖用户设置。</summary>
        private void EnsureCustomCategory(string name, CategoryIconKind icon)
        {
            if (config.CustomCategories.Contains(name)) return;
            config.CustomCategories.Add(name);
            config.CategoryIconNames[CategoryIconKey(name)] = icon.ToString();
        }

        private void RemoveFromCustom(AppInfo app)
        {
            if (app == null) return;
            List<AppInfo> one = new List<AppInfo>();
            one.Add(app);
            RemoveFromCustom(one);
        }

        private void RemoveFromCustom(List<AppInfo> apps)
        {
            if (apps == null || apps.Count == 0) return;
            if (!ConfirmDialog.Show("从自定义移除", "把选中的 " + apps.Count + " 个项目从自定义分类移除？", "移除", "取消")) return;
            // 在某个自定义分类中只移除该分类归属；在全部/搜索等聚合视图中移除所有自定义归属
            bool scoped = config.CustomCategories.Contains(currentCategory);
            bool changed = false;
            for (int i = 0; i < apps.Count; i++)
            {
                AppInfo app = apps[i];
                if (app == null) continue;
                string ov;
                if (config.CategoryOverride.TryGetValue(app.Key, out ov)
                    && config.CustomCategories.Contains(ov) && (!scoped || ov == currentCategory))
                {
                    config.CategoryOverride.Remove(app.Key);
                    app.Category = CategoryRules.Classify(app.Name);
                    changed = true;
                }
                if (scoped)
                {
                    if (CollectionOps.RemoveMember(config, app.Key, currentCategory)) changed = true;
                    continue;
                }
                List<string> extra;
                if (!config.ItemCategories.TryGetValue(app.Key, out extra)) continue;
                List<string> custom = extra.FindAll(delegate(string value) { return config.CustomCategories.Contains(value); });
                foreach (string category in custom)
                    if (CollectionOps.RemoveMember(config, app.Key, category)) changed = true;
            }
            if (!changed) return;
            config.Save();
            RefreshGrid();
        }

        private void CopyText(string text)
        {
            try { Clipboard.SetText(text ?? string.Empty); } catch { }
        }

        /// <summary>多选「复制名称」：每项名称一行（对齐资源管理器多选复制）。</summary>
        private static string JoinNames(List<AppInfo> apps)
        {
            List<string> lines = new List<string>();
            if (apps != null)
                for (int i = 0; i < apps.Count; i++)
                    if (apps[i] != null) lines.Add(apps[i].Name ?? string.Empty);
            return string.Join("\r\n", lines.ToArray());
        }

        /// <summary>多选「复制路径」：每项路径一行（对齐资源管理器多选复制）。</summary>
        private static string JoinPaths(List<AppInfo> apps)
        {
            List<string> lines = new List<string>();
            if (apps != null)
                for (int i = 0; i < apps.Count; i++)
                    if (apps[i] != null) lines.Add(apps[i].TargetPath ?? string.Empty);
            return string.Join("\r\n", lines.ToArray());
        }

        // ===== 添加 / 移除条目 =====

        // ===== 顶栏下拉菜单：同一个按钮在菜单已展开时再点一次是收起，而不是关掉重开 =====
        // 菜单在按钮按下时已因主窗口重新激活而失焦关闭，所以必须在 MouseDown 时记下「当时是否展开」。
        private MenuWindow topBarMenu;
        private Control topBarMenuOwner;
        private bool menuWasOpenOnPress;

        /// <summary>按钮按下时记录它自己的菜单是否正处于展开状态。</summary>
        private void NoteMenuPress(Control owner)
        {
            menuWasOpenOnPress = topBarMenu != null && !topBarMenu.IsDisposed && topBarMenuOwner == owner;
        }

        /// <summary>取走「这次点击是收起」标记；为 true 时调用方应直接返回，不再重开菜单。</summary>
        private bool ConsumeMenuToggle(Control owner)
        {
            bool wasOpen = menuWasOpenOnPress && topBarMenuOwner == owner;
            menuWasOpenOnPress = false;
            return wasOpen;
        }

        /// <summary>登记当前展开的顶栏菜单，关闭时自动清空。</summary>
        private void TrackTopBarMenu(MenuWindow menu, Control owner)
        {
            menu.KeyboardNavigation = true;
            topBarMenu = menu;
            topBarMenuOwner = owner;
            menu.FormClosed += delegate
            {
                if (topBarMenu == menu) { topBarMenu = null; topBarMenuOwner = null; }
            };
        }

        /// <summary>
        /// 点击「+ 添加」：软件模式只能添加软件，直接打开软件选择；
        /// 资源模式弹出菜单，按当前分类自适应——照片/视频/音乐等分类分别添加对应类型。
        /// </summary>
        private void OnAdd(object sender, EventArgs e)
        {
            if (!CanEditCategory(currentCategory))
            {
                ShowNotice("当前分类不支持添加");   // 按钮常驻显示：置灰时点击给出原因
                return;
            }
            if (contentMode != SidebarControl.ContentMode.Website)
            {
                PickSoftware();
                return;
            }
            if (ConsumeMenuToggle(addBtn)) return;   // 菜单已展开：这次点击是收起
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            MenuWindow.MenuItem paste = MkMenu("粘贴文件  Ctrl+V", delegate { grid.Focus(); PasteImportFiles(); });
            paste.Disabled = !CanImportHere || !ClipboardHasFiles();
            items.Add(paste);
            items.Add(MkMenu("导入记录…", ShowImportHistory));
            items.Add(MkSep());
            if (currentCategory == "照片") items.Add(MkMenu("整理本机照片…", OrganizeLocalPhotos));
            else if (currentCategory == "视频") items.Add(MkMenu("整理本机视频…", OrganizeLocalVideos));
            string typeName = MediaRules.ResourceCategoryTypeName(currentCategory);
            items.Add(MkMenu("添加" + typeName + "…", delegate { PickFiles(); }));
            if (string.Equals(currentCategory, "音乐", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(MkMenu("扫描本机音乐…", delegate { ScanLocalMusic(); }));
                items.Add(MkMenu("清理失效音乐记录…", delegate { CheckMissingMusicEntries(); }));
            }
            items.Add(MkMenu("添加文件夹…", delegate { PickFolder(); }));
            MenuWindow mw = new MenuWindow(items, 180);
            mw.Location = FixLocation(addBtn.PointToScreen(new Point(0, addBtn.Height)), mw.Size);
            TrackTopBarMenu(mw, addBtn);
            mw.Show(this);
        }

        // 添加软件：PickSoftware 见 MainForm.AddPage.cs（已安装的软件和 .exe 在同一个添加页里勾选）

        /// <summary>
        /// 把勾选的已安装软件加入分类：与拖到侧栏「加入分类」是同一操作，原分类不变，不重复登记程序文件。
        /// 程序文件已不存在的条目不加入，并告知用户。
        /// </summary>
        private void AddPickedSoftware(List<AppInfo> picked, string category)
        {
            if (picked == null || picked.Count == 0) return;
            List<AppInfo> usable = new List<AppInfo>();
            List<string> missing = new List<string>();
            foreach (AppInfo a in picked)
            {
                if (a == null) continue;
                if (Scanner.IsAliveTarget(a.TargetPath, a.IsUwp)) usable.Add(a);
                else missing.Add(a.DisplayName());
            }
            if (missing.Count > 0)
                MessageDialog.Show(this, "以下 " + missing.Count + " 项的程序文件已不存在，未添加：\n" + string.Join("\n", missing.Take(10).ToArray())
                    + (missing.Count > 10 ? "\n……" : ""), "添加软件", MessageBoxButtons.OK, MessageBoxIcon.Information);
            AddItemsToCategory(usable, category);
        }

        /// <summary>
        /// “添加软件”候选：扫描到的已安装软件（含 Office、应用商店应用）中尚未出现在该分类的条目，按名称排序。
        /// 文件夹、文档、网址、资源文件、隐藏项和没有启动目标的条目不列。internal 供回归测试。
        /// </summary>
        internal List<AppInfo> PickableSoftware(IEnumerable<AppInfo> apps, string category)
        {
            List<AppInfo> candidates = new List<AppInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);   // 与分类归属记录的键比较方式一致
            foreach (AppInfo a in apps)
            {
                if (a == null || string.IsNullOrEmpty(a.Key) || string.IsNullOrEmpty(a.Name)) continue;
                if (a.IsFolder || !Scanner.IsSoftwareTarget(a) || Scanner.IsUrl(a.TargetPath)) continue;
                if (!a.IsUwp && string.IsNullOrEmpty(a.TargetPath)) continue;
                if (!ShouldShow(a) || IsResourceEntry(a) || InCategory(a, category)) continue;
                if (seen.Add(a.Key)) candidates.Add(a);
            }
            // 旧版把程序按路径登记在分类里：这些程序已经显示在该分类，不再列出。只批量查候选路径，不遍历整张收录表。
            Dictionary<string, List<AddedEntry>> registered = AddedIndexLookups(
                candidates.Where(a => !Scanner.IsAppsFolderTarget(a.TargetPath)).Select(a => a.TargetPath));
            candidates.RemoveAll(a =>
            {
                List<AddedEntry> known;
                return !string.IsNullOrEmpty(a.TargetPath) && registered.TryGetValue(a.TargetPath, out known)
                    && known != null && known.Any(e => e != null && e.Category == category);
            });
            candidates.Sort((x, y) => string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase));
            return candidates;
        }

        // 资源页面添加文件、文件夹：PickFiles / PickFolder / CloseAddPage 见 MainForm.AddPage.cs


        private void AddPaths(string[] paths, string category, string collectionKey = null)
        {
            if (paths == null || paths.Length == 0 || !CanEditCategory(category)) return;
            bool resource = contentMode == SidebarControl.ContentMode.Website;
            bool crossVolume = false;
            if (resource)
            {
                crossVolume = !ResourceStore.CanMoveWithinSourceVolume(ActiveResourceStoreRoots(), paths,
                    paths.Select(p => Directory.Exists(p)).ToList(), category);
            }
            else
            {
                foreach (string path in paths)
                {
                    try
                    {
                        bool folder = Directory.Exists(path);
                        if (!FileImport.SameVolume(path, StoreDirectory(category, false, folder))) { crossVolume = true; break; }
                    }
                    catch { crossVolume = true; break; }
                }
            }
            // 软件页面只原位登记程序，不复制文件：跨磁盘提示只对资源导入有意义。
            // 走 ShowNotice：导入进行中/结果展示中改用浮层，避免清掉正在显示的进度条。
            if (crossVolume && resource) ShowNotice("跨磁盘添加：将复制到存储位置并保留源文件…");
            ImportDuplicateDecision duplicateDecision = PrecheckImportDuplicates(paths, category, resource,
                resource ? "添加文件" : "添加软件");
            if (duplicateDecision == null) { ShowNotice("已取消本次导入，源文件未改动。"); return; }
            ImportOperation operation = crossVolume ? ImportOperation.Copy
                : resource && category == "证件" ? ImportOperation.Auto : ImportOperation.Move;
            QueueImport(paths, operation, category, collectionKey, resource, 0,
                duplicateDecision: duplicateDecision, promptDuplicates: true);
        }

        /// <summary>目录 dir 下不重名的落点路径：重名时追加 _1、_2…（与入库规则一致）。internal 供自测验证。</summary>
        internal static string UniqueDest(string dir, string name)
        {
            string dest = Path.Combine(dir, name);
            int i = 1;
            while (File.Exists(dest) || Directory.Exists(dest))
            {
                dest = Path.Combine(dir,
                    Path.GetFileNameWithoutExtension(name) + "_" + i + Path.GetExtension(name));
                i++;
            }
            return dest;
        }

        /// <summary>只计算默认管理根，不创建目录、不写回配置；供设置页展示。</summary>
        private string ConfiguredManageRoot()
        {
            if (!string.IsNullOrEmpty(config.ManageRootPath)) return DesktopOrganizer.NormalizeRoot(config.ManageRootPath);
            if (Directory.Exists(@"H:\")) return @"H:\Manage";
            return DesktopOrganizer.QuickCenterDir;
        }

        private string DefaultResourceStoreRoot()
        {
            return Path.Combine(ConfiguredManageRoot(), "Resources");
        }

        /// <summary>资源存储位置：只解析配置，不产生目录或配置写入。</summary>
        private string ConfiguredResourceStorePath()
        {
            return ResourceStore.PrimaryRoot(config, DefaultResourceStoreRoot());
        }

        private List<string> ActiveResourceStoreRoots()
        {
            return ResourceStore.ActiveRoots(config, DefaultResourceStoreRoot());
        }

        private List<string> KnownResourceStoreRoots()
        {
            return ResourceStore.KnownRoots(config, DefaultResourceStoreRoot());
        }

        /// <summary>复制本机存储位置设置，供备份包导入继续保留多位置配置。</summary>
        private static void CopyResourceStoreLocations(AppConfig source, AppConfig target)
        {
            target.ResourceStoreLocations = new List<ResourceStoreLocation>();
            foreach (ResourceStoreLocation location in source.ResourceStoreLocations ?? new List<ResourceStoreLocation>())
                if (location != null) target.ResourceStoreLocations.Add(location.Clone());
            target.ResourceStorePath = source.ResourceStorePath;
        }

        /// <summary>首个启用位置；全部停用时仅回退默认目录用于展示，不参与导入。</summary>
        private string ResourceStoreRoot()
        {
            List<string> roots = ActiveResourceStoreRoots();
            string root = roots.Count > 0 ? roots[0] : Path.Combine(ResolveManageRoot(), "Resources");
            try { Directory.CreateDirectory(root); }
            catch { }
            return root;
        }

        /// <summary>资源分类的存储目录：资源存储根目录下的分类子目录（分类名做非法字符替换）。</summary>
        private string ResourceStoreOf(string category)
        {
            string dir = ResourceStore.CategoryDirectory(ResourceStoreRoot(), category);
            try { Directory.CreateDirectory(dir); }
            catch { }
            return dir;
        }

        /// <summary>把分类名转换为合法目录名：替换非法字符并去除首尾空格/句点。</summary>
        private static string SafeDirName(string name)
        {
            return ResourceStore.SafeCategoryDirectory(name);
        }

        /// <summary>解析收纳根路径：配置 ManageRootPath 可用则用之，否则默认 H:\Manage，再回退本地 QuickCenter。</summary>
        private string ResolveManageRoot()
        {
            if (!string.IsNullOrEmpty(config.ManageRootPath))
            {
                string p = DesktopOrganizer.NormalizeRoot(config.ManageRootPath);
                try { Directory.CreateDirectory(p); return p; }
                catch { }
            }
            // 默认 H:\Manage（R20）
            string hdrive = @"H:\Manage";
            try
            {
                if (Directory.Exists(@"H:\") || DriveInfo.GetDrives().Any(d => d.Name.StartsWith("H:", StringComparison.OrdinalIgnoreCase)))
                {
                    Directory.CreateDirectory(hdrive);
                    return hdrive;
                }
            }
            catch { }
            return DesktopOrganizer.QuickCenterDir;
        }

        // ===== 状态栏 =====

        private System.Windows.Forms.Timer noticeTimer;
        private string noticeText;

        /// <summary>
        /// 状态栏短暂提示（不打断操作）：数秒后自动收起；期间状态栏被其它操作占用则不再收起。
        /// 导入进行中或导入结果仍在展示（可点击查看记录）时不占用状态栏，改为在状态栏位置浮出提示。
        /// </summary>
        private void ShowNotice(string text)
        {
            if (importRunning || importStatusShown)
            {
                Point at = PointToClient(statusBar.Visible ? statusBar.PointToScreen(Point.Empty) : PointToScreen(new Point(16, ClientSize.Height - 40)));
                importTip.Show(text, this, at.X + 8, Math.Max(0, at.Y - 28), 5000);
                return;
            }
            ShowStatusBar(text, 0, 0);
            noticeText = text;
            if (noticeTimer == null)
            {
                noticeTimer = new System.Windows.Forms.Timer { Interval = 5000 };
                noticeTimer.Tick += delegate
                {
                    noticeTimer.Stop();
                    if (statusBar.Visible && statusLabel.Text == noticeText) HideStatusBar();
                };
            }
            noticeTimer.Stop();
            noticeTimer.Start();
        }

        private void ShowStatusBar(string text, int value, int total)
        {
            ResetImportStatus();
            statusBar.Visible = true;
            statusLabel.Text = text;
            statusProgress.Visible = total > 0;
            statusDetail.Visible = total > 0;
            statusProgress.Maximum = Math.Max(1, total);
            statusProgress.Value = Math.Min(value, statusProgress.Maximum);
            statusDetail.Text = string.Empty;
            statusBar.BringToFront();
            KeepOverlayPageOnTop();   // 状态条在内容区底部，不能盖住添加页、选封面页的按钮
            LayoutControls();
        }

        private void UpdateStatus(int index, int total, string currentName)
        {
            if (statusBar == null || statusBar.IsDisposed || statusBar.Disposing
                || !statusBar.IsHandleCreated || IsDisposed || Disposing)
                return;
            if (statusBar.InvokeRequired)
            {
                try
                {
                    statusBar.BeginInvoke((Action)delegate
                    {
                        if (!statusBar.IsDisposed && !statusBar.Disposing && !IsDisposed && !Disposing)
                            UpdateStatus(index, total, currentName);
                    });
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }
            if (statusProgress == null || statusDetail == null || statusProgress.IsDisposed || statusDetail.IsDisposed)
                return;
            statusProgress.Value = Math.Min(index + 1, statusProgress.Maximum);
            statusDetail.Text = (index + 1) + "/" + total + "  " + currentName;
        }

        private void HideStatusBar()
        {
            ResetImportStatus();
            statusBar.Visible = false;
            LayoutControls();
        }

        /// <summary>是否为软件可执行文件（.exe）。</summary>
        private static bool IsSoftwareFile(string path)
        {
            return string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>判断 path 是否位于目录 dir 之下（含自身）。internal 供自测验证。</summary>
        internal static bool IsUnder(string dir, string path)
        {
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(path)) return false;
            try
            {
                string d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// 从当前分类移除条目；单选与多选共用相同的归属处理。
        /// </summary>
        private void RemoveFromCategory(AppInfo app)
        {
            if (app == null) return;
            RemoveTargetsFromCategory(new List<AppInfo> { app }, currentCategory);
        }

        /// <summary>
        /// 批量从指定分类移除：额外归属仅移出该分类，保留收录记录与磁盘文件；
        /// 默认归属记录分类排除，手动覆盖撤销后重扫还原。一次确认、一次落盘与刷新。
        /// </summary>
        private void RemoveTargetsFromCategory(List<AppInfo> targets, string category)
        {
            if (targets == null || targets.Count == 0) return;
            string msg = "从「" + category + "」移除选中的 " + targets.Count + " 个项目？\n文件与收录记录会保留，可从全部列表重新添加。";
            if (!ConfirmDialog.Show("移除条目", msg, "移除", "取消")) return;

            bool changed = false;
            bool recordsChanged = false;
            List<Action> rollback = new List<Action>();
            for (int i = 0; i < targets.Count; i++)
            {
                AppInfo a = targets[i];
                if (a == null) continue;
                // 额外归属（拖放加入）：仅移出该分类
                if (IsInExtraCategory(a, category))
                {
                    if (CollectionOps.RemoveMember(config, a.Key, category))
                    {
                        changed = true;
                        rollback.Add(delegate { CollectionOps.AddMember(config, a.Key, category); });
                    }
                    if (!InCategory(a, category)) continue;
                }
                // 撤销路径键与旧版名称键的分类覆盖；重扫恢复原始归属。
                string overrideCat;
                if (config.CategoryOverride.TryGetValue(a.Key, out overrideCat) && overrideCat == category)
                {
                    config.CategoryOverride.Remove(a.Key);
                    rollback.Add(delegate { config.CategoryOverride[a.Key] = category; });
                    changed = recordsChanged = true;
                }
                string legacyKey = "af:" + Scanner.NormalizeEntryName(a.Name);
                if (config.CategoryOverride.TryGetValue(legacyKey, out overrideCat) && overrideCat == category)
                {
                    config.CategoryOverride.Remove(legacyKey);
                    rollback.Add(delegate { config.CategoryOverride[legacyKey] = category; });
                    changed = recordsChanged = true;
                }
                if (SetCategoryExcluded(a, category, true))
                {
                    changed = true;
                    rollback.Add(delegate { SetCategoryExcluded(a, category, false); });
                }
            }
            if (!changed) return;
            if (!config.Save())
            {
                for (int i = rollback.Count - 1; i >= 0; i--) rollback[i]();
                ShowStatusBar("移除未保存，请检查磁盘空间和目录权限后重试。", 0, 0);
                return;
            }
            RefreshGrid();   // 先移出当前列表，不等待后台扫描完成
            if (recordsChanged) StartScan(false);   // 分类覆盖有变动：后台重扫恢复原始归属
        }

        /// <summary>记录/撤销分类排除；重新加入或移动到该分类时清除，不影响其他分类和隐藏状态。</summary>
        private bool SetCategoryExcluded(AppInfo app, string category, bool excluded)
        {
            if (string.IsNullOrEmpty(app.Key)) return false;
            List<string> cats;
            if (!config.ExcludedCategories.TryGetValue(app.Key, out cats))
            {
                if (!excluded) return false;
                cats = new List<string>();
                config.ExcludedCategories[app.Key] = cats;
            }
            if (excluded)
            {
                if (cats.Contains(category)) return false;
                cats.Add(category);
                return true;
            }
            bool changed = cats.Remove(category);
            if (cats.Count == 0) config.ExcludedCategories.Remove(app.Key);
            return changed;
        }

        /// <summary>查找指定路径在给定分类下的 AddedItems 下标，未命中返回 -1。</summary>
        private int FindAddedEntry(string path, string category)
        {
            if (string.IsNullOrEmpty(path)) return -1;
            List<AddedEntry> list = AddedIndexLookup(path);
            if (list == null) return -1;
            for (int i = 0; i < list.Count; i++)
                if (list[i].Category == category)
                    return 0;
            return -1;
        }

        /// <summary>路径是否在任意分类下被用户添加过。</summary>
        private bool IsAddedAnywhere(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return AddedIndexLookup(path) != null;
        }

        // ===== AddedItems 索引（热路径 O(1) 查找；结构性修改后必须失效） =====

        /// <summary>使 AddedItems 索引失效（下一次访问时按需重建）。</summary>
        private void InvalidateAddedIndex()
        {
            addedIndexDirty = true;
        }

        /// <summary>按路径（OrdinalIgnoreCase）查找该路径下的全部记录；不存在返回 null。</summary>
        private List<AddedEntry> AddedIndexLookup(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (config.Database != null)
            {
                List<AddedEntry> entries = config.AddedItems.ByPath(path);
                return entries.Count == 0 ? null : entries;
            }
            EnsureAddedIndex();
            List<AddedEntry> list;
            return addedIndex.TryGetValue(path, out list) ? list : null;
        }

        private Dictionary<string, List<AddedEntry>> AddedIndexLookups(IEnumerable<string> paths, bool includeOrigins = false)
        {
            if (config.Database != null) return config.AddedItems.LookupMany(paths, includeOrigins);
            Dictionary<string, List<AddedEntry>> result =
                new Dictionary<string, List<AddedEntry>>(StringComparer.OrdinalIgnoreCase);
            EnsureAddedIndex();
            foreach (string path in paths)
            {
                if (string.IsNullOrEmpty(path)) continue;
                List<AddedEntry> list;
                if (addedIndex.TryGetValue(path, out list)
                    || includeOrigins && addedOriginIndex.TryGetValue(path, out list)) result[path] = list;
            }
            return result;
        }

        /// <summary>确保索引可用：脏标记时按当前 config.AddedItems 重建。</summary>
        private void EnsureAddedIndex()
        {
            if (!addedIndexDirty && addedIndex != null && addedOriginIndex != null) return;
            Dictionary<string, List<AddedEntry>> map = new Dictionary<string, List<AddedEntry>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<AddedEntry>> origins = new Dictionary<string, List<AddedEntry>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < config.AddedItems.Count; i++)
            {
                AddedEntry e = config.AddedItems[i];
                if (e == null || string.IsNullOrEmpty(e.Path)) continue;
                List<AddedEntry> list;
                if (!map.TryGetValue(e.Path, out list))
                {
                    list = new List<AddedEntry>(2);
                    map[e.Path] = list;
                }
                list.Add(e);
                if (!string.IsNullOrEmpty(e.OriginPath))
                {
                    if (!origins.TryGetValue(e.OriginPath, out list)) { list = new List<AddedEntry>(1); origins[e.OriginPath] = list; }
                    list.Add(e);
                }
            }
            addedIndex = map;
            addedOriginIndex = origins;
            addedIndexDirty = false;
        }

        /// <summary>
        /// 列表行右侧第二个按钮：进入集合后为「移除」（仅从当前集合移出，分类与「全部资源」中的归属不变）；
        /// 资源模式分类/全部资源下为「删除」（与右键「删除」同语义：文件移入回收站并清理收录）；
        /// 软件模式与未进入集合的搜索态为「删除」（仅移除收录记录，不动磁盘）。
        /// </summary>
        private void OnGridRowRemove(AppInfo app)
        {
            if (app == null) return;
            if (contentMode == SidebarControl.ContentMode.Website)
            {
                // 集合视图（含集合内搜索）：行按钮是「移除」，只解除集合归属
                if (currentCollection != null) { RemoveItemFromCategory(app, currentCollection); return; }
                // 资源分类/全部资源/未进入集合的搜索：行按钮「删除」与右键菜单「删除」同语义
                if (CanDeleteEntryDisk(app)) { ConfirmDeleteEntryDisk(app); return; }
                DeleteAddedEntry(app);
                return;
            }
            DeleteAddedEntry(app);
        }

        /// <summary>键盘 Delete：与行按钮同语义，但集合内一次移出全部选中项，磁盘删除也只确认一次。</summary>
        private void OnGridSelectionRemove(List<AppInfo> apps)
        {
            if (apps == null || apps.Count == 0) return;
            if (contentMode == SidebarControl.ContentMode.Website)
            {
                if (currentCollection != null)
                {
                    RemoveItemsFromCategory(apps, currentCollection);
                    return;
                }
                List<AppInfo> disk = DeletableEntries(apps);
                if (disk.Count > 0 && !ConfirmDeleteEntriesDisk(disk)) return;
                HashSet<string> diskPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (AppInfo a in disk) if (a != null && a.TargetPath != null) diskPaths.Add(a.TargetPath);
                List<AppInfo> records = new List<AppInfo>();
                foreach (AppInfo a in apps) if (a != null && !diskPaths.Contains(a.TargetPath ?? "")) records.Add(a);
                if (records.Count > 0) DeleteAddedEntries(records);
                return;
            }
            DeleteAddedEntries(apps);
        }

        /// <summary>
        /// 可“从当前分类移除”的目标：当前分类可编辑，且（搜索态下）条目确实属于当前分类。
        /// 搜索结果是全局的，对不在该分类的条目写排除记录会让它以后被悄悄隐藏。
        /// </summary>
        private List<AppInfo> RemovableFromCurrent(List<AppInfo> targets)
        {
            List<AppInfo> result = new List<AppInfo>();
            if (targets == null || !CanEditCategory(currentCategory)) return result;
            foreach (AppInfo a in targets)
                if (a != null && (!SearchActive || InCategory(a, currentCategory))) result.Add(a);
            return result;
        }

        /// <summary>删除：移除用户添加的条目记录（不动磁盘文件）。</summary>
        private void DeleteAddedEntry(AppInfo app)
        {
            if (app == null) return;
            List<AppInfo> one = new List<AppInfo>();
            one.Add(app);
            DeleteAddedEntries(one);
        }

        /// <summary>批量移除收录记录（不动磁盘文件）：一次确认、一次保存、一次刷新。</summary>
        private void DeleteAddedEntries(List<AppInfo> apps)
        {
            List<AppInfo> valid = new List<AppInfo>();
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AppInfo app in apps)
            {
                if (app == null || string.IsNullOrEmpty(app.TargetPath)) continue;
                if (!paths.Add(app.TargetPath)) continue;
                if (config.AddedItems.ByPath(app.TargetPath).Count > 0) valid.Add(app);
            }
            if (valid.Count == 0) return;
            string msg = valid.Count == 1
                ? "删除「" + valid[0].Name + "」？\n只移除记录，不删除磁盘文件。"
                : "删除这 " + valid.Count + " 个条目？\n只移除记录，不删除磁盘文件。";
            if (!ConfirmDialog.ShowDanger("删除条目", msg, "删除")) return;
            bool removed = false;
            foreach (AppInfo app in valid)
            {
                foreach (AddedEntry e in config.AddedItems.ByPath(app.TargetPath))
                {
                    if (string.Equals(e.Path, app.TargetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        config.AddedItems.Remove(e);
                        removed = true;
                    }
                }
                // 该路径的收录记录已全部移除：以 add:路径 为键的收藏、隐藏、分类覆盖、额外归属、排序一并清理，不留残留
                PurgeEntryKeys(app.TargetPath, "add:" + app.TargetPath);
            }
            if (!removed) return;
            InvalidateAddedIndex();
            config.Save();
            StartScan(false);
        }

        // ===== 桌面收纳 =====

        private void OnOrganize(object sender, EventArgs e)
        {
            if (ConsumeMenuToggle(organizeBtn)) return;   // 菜单已展开：这次点击是收起
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            items.Add(MkMenu("立即整理", DoOrganize));
            items.Add(MkMenu("桌面收纳设置…", delegate { OpenSettingsSection(SettingsPage.SettingsSection.DesktopBackup); }));
            MenuWindow mw = new MenuWindow(items, 164);
            Size size = new Size(Dpi(mw.Width), Dpi(mw.Height));
            mw.Location = FixLocation(organizeBtn.PointToScreen(new Point(organizeBtn.Width - size.Width, organizeBtn.Height + Dpi(4))), size);
            TrackTopBarMenu(mw, organizeBtn);
            organizeBtn.MenuOpen = true;
            mw.FormClosed += delegate { if (!organizeBtn.IsDisposed) organizeBtn.MenuOpen = false; };
            mw.Show(this);
        }

        private void DoUpdateBackup()
        {
            if (DesktopWorkBlocked(desktopBackupPanel)) return;
            if (!ConfirmDialog.Show("更新备份清单", "重新扫描收纳目录并刷新还原清单？\n不会移动或删除桌面文件。", "更新", "取消")) return;
            RunDesktopOperation("正在更新备份清单…", delegate { return organizer.UpdateBackup(); },
                delegate(int n) { return "备份清单已更新，当前 " + n + " 项。"; });
        }

        private void DoOrganize()
        {
            if (DesktopWorkBlocked(desktopBackupPanel)) return;
            DesktopOrganizeOptions options = new DesktopOrganizeOptions(config);
            if (options.ScopeText.Length == 0)
            {
                OpenSettingsSection(SettingsPage.SettingsSection.DesktopBackup);
                desktopBackupPanel.SetStatus("请至少选择一项收纳范围。", true);
                return;
            }
            using (MessageForm confirm = new MessageForm("整理桌面", "方式：" + options.ModeText
                + (options.Copy ? "（保留桌面原件）" : "（移动桌面原件）") + "\r\n范围：" + options.ScopeText
                + "\r\n将处理个人和公共桌面，公共桌面变动会影响其他用户。",
                new string[] { "开始整理", "修改设置", "取消" }, new DialogResult[] { DialogResult.OK, DialogResult.Retry, DialogResult.Cancel }, options.Copy ? 0 : 2, DialogResult.Cancel))
            {
                ConfirmDialog.ShowModal(confirm, this);
                if (confirm.Result == DialogResult.Retry) OpenSettingsSection(SettingsPage.SettingsSection.DesktopBackup);
                if (confirm.Result != DialogResult.OK) return;
            }
            DesktopOrganizer worker = organizer;
            RunDesktopOperation("正在整理桌面…", delegate { return worker.TidyDesktop(Application.ExecutablePath, options); },
                delegate(int n) { return "已收纳 " + n + " 项（" + options.ModeText + "）。"; }, worker);
        }

        private void RunDesktopOperation(string status, Func<int> operation, Func<int, string> successText, DesktopOrganizer organized = null)
        {
            if (!BeginDesktopPanelWork(desktopBackupPanel)) return;
            desktopBackupPanel.SetStatus(status, false);
            ShowStatusBar(status, 0, 0);
            AppConfig cfg = config;
            ThreadPool.QueueUserWorkItem(delegate
            {
                int count = 0;
                Exception failure = null;
                string saveError = null;
                AppConfig.BeginSaveBatch();
                try { count = operation(); }
                catch (Exception ex) { failure = ex; Paths.LogError(ex); }
                finally { saveError = AppConfig.EndSaveBatch(); }
                RunOnUi(delegate
                {
                    EndDesktopPanelWork(desktopBackupPanel);
                    HideStatusBar();
                    RefreshDesktopBackupPanel();   // 设置页里的桌面备份清单开着时，换上整理或还原之后的清单
                    ReportBatchSaveFailure(cfg, saveError);
                    if (saveError != null || failure != null)
                        desktopBackupPanel.SetStatus("操作未完成：" + (saveError ?? failure.Message), true);
                    if (failure != null)
                    {
                        MessageDialog.Show("操作失败：" + failure.Message, "整理桌面",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    ReloadLibrary();
                    if (saveError == null)
                    {
                        string warning = organized == null ? string.Empty : organized.OrganizeWarning;
                        string text = successText(count) + warning;
                        desktopBackupPanel.SetStatus(text, warning.Length > 0);
                        if (!settingsOpen) ShowNotice(text);
                    }
                });
            });
        }

        /// <summary>整理/还原/自动收纳/布局恢复是否仍在后台搬动文件。</summary>
        private bool DesktopWorkRunning()
        {
            return desktopOperationRunning || pendingAutoStash != 0 || DesktopOrganizer.IsOperationRunning;
        }

        /// <summary>
        /// 后台批量操作结束后（界面线程）：期间如有保存失败，统一恢复为数据库已提交状态并只提示一次。
        /// 配置对象已被整体替换（布局恢复/导入）时旧对象的失败只记日志，不能拿旧对象覆盖当前状态。
        /// </summary>
        private void ReportBatchSaveFailure(AppConfig cfg, string error)
        {
            if (error == null) return;
            if (ReferenceEquals(cfg, config)) cfg.ReportSaveFailure(error);
            else Paths.LogError(new IOException("后台操作保存失败（配置已重新加载）：" + error));
        }

        /// <summary>布局恢复后：重载配置、重建扫描器与列表，并把设置页状态同步到恢复后的值。</summary>
        private void ReloadAfterRestore()
        {
            config = AppConfig.Load();
            // 恢复已提交后不能再沿用旧会话。加载失败时默认配置的自动扫描也不能启动。
            if (config.LoadFailed) config.AutoScan = false;
            BindDatabaseErrors();
            InvalidateAddedIndex();   // config 对象已整体替换：旧索引仍指向旧配置，必须重建
            scanner = new Scanner(config);
            organizer = new DesktopOrganizer(config);
            grid.GridMode = GetCategoryGridMode(currentCategory);
            RestoreViewToggle(grid.GridMode);
            SyncHeaderStrip();
            BindSettingsPage();
            StartAutoScan();
            if (config.LoadFailed)
            {
                MessageDialog.Show(this, "无法读取更新后的配置，已暂停自动扫描和桌面操作。请重新启动应用并检查数据。",
                    "配置重载失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SeparateCrossModeCategories();   // 布局备份等旧快照可能带回同名分类
            MigrateSoftwareFiles();          // 旧快照也可能带回软件页面里的文件条目
            RebuildSidebar();
            StartScan();
            Invalidate();
        }

        /// <summary>启动或整库替换后：拆分历史遗留的跨模式同名分类，保存成功后提示一次。</summary>
        private void SeparateCrossModeCategories()
        {
            if (config == null || config.LoadFailed) return;
            List<string[]> renamed = config.SeparateCrossModeCategories();
            if (renamed.Count == 0) return;
            // 失败时已整体回滚并提示；没有保存成功的拆分会在下次启动重新执行
            if (!config.Save("migration.categories.split")) return;
            List<string> parts = new List<string>();
            foreach (string[] r in renamed)
                parts.Add((r[2] == "resource" ? "资源" : "软件") + "分类「" + r[0] + "」重命名为「" + r[1] + "」");
            ShowNotice("同名分类已拆分：" + string.Join("；", parts.ToArray()));
        }

        /// <summary>
        /// 启动或整库替换后：软件页面只收录软件，把软件侧收录的文件/文件夹迁到资源页面（只改记录，磁盘文件不动），
        /// 保存成功后提示一次。保存失败时已整体回滚并重载，下次启动重新执行。
        /// </summary>
        private void MigrateSoftwareFiles()
        {
            if (config == null || config.LoadFailed) return;
            List<string[]> migrated;
            // 迁移先读后改：读库失败时内存未改动，记日志后照常启动，下次启动重试
            try { migrated = config.MigrateSoftwareFilesToResources(); }
            catch (Exception ex) { Paths.LogError(new IOException("软件页面文件迁移读取失败，下次启动重试。", ex)); return; }
            if (migrated.Count == 0) return;
            bool saved = config.Save("migration.software.files");
            InvalidateAddedIndex();   // 成功或失败（内存已从数据库重载）都要按新记录重建路径索引
            if (!saved) return;
            Dictionary<string, int> counts = new Dictionary<string, int>();
            List<string> order = new List<string>();
            foreach (string[] m in migrated)
            {
                int n;
                if (!counts.TryGetValue(m[1], out n)) order.Add(m[1]);
                counts[m[1]] = n + 1;
            }
            List<string> parts = new List<string>();
            foreach (string category in order) parts.Add("「" + category + "」" + counts[category] + " 项");
            ShowNotice("软件页面不再收录文件：已将 " + migrated.Count + " 个文件/文件夹移到资源页面（"
                + string.Join("、", parts.ToArray()) + "），磁盘位置不变");
        }

        /// <summary>导出备份包（.ambak，仅记录与设置，不含物理文件）。</summary>
        private void ExportBackup()
        {
            if (layoutBackupPanel.Busy) return;
            string path = PathPickerDialog.Pick(new PathPickerOptions
            {
                Title = "导出备份包",
                Hint = "把分类、集合和设置导出成 .ambak 备份包（不含文件本身）；选好位置，可以在下面改文件名。",
                Mode = PathPickerMode.SaveFile,
                ConfirmText = "导出",
                FileName = "AppManagerBackup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".ambak",
                Extensions = new string[] { ".ambak" }
            });
            if (path == null || !BeginPackage("正在导出备份包…")) return;
            AppConfig current = config;
            RunPackageStep(delegate { return current.ExportTo(path) ? null : "导出失败：请检查目标路径和可用空间。"; },
                delegate { EndPackage("已导出备份包：" + path, false); });
        }

        private bool BeginPackage(string status)
        {
            if (layoutBackupPanel.Busy) return false;
            if (DesktopWorkRunning())
            {
                layoutBackupPanel.SetPackageStatus("桌面收纳正在进行，请稍后再试。", true);
                return false;
            }
            if (autoScan != null) autoScan.Pause();
            layoutBackupPanel.SetPackageBusy(true, status, false);
            return true;
        }

        private void EndPackage(string status, bool warning)
        {
            layoutBackupPanel.SetPackageBusy(false, status, warning);
            if (autoScan != null) autoScan.Resume();
        }

        private void RunPackageStep(Func<string> work, Action success)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error;
                try { error = DesktopOrganizer.RunExclusive(work); }
                catch (Exception ex) { Paths.LogError(ex); error = "备份包操作失败：" + ex.Message; }
                RunOnUi(delegate
                {
                    if (error != null) EndPackage(error, true);
                    else success();
                });
            });
        }

        /// <summary>导入备份包（.ambak）：后台校验通过并确认后整库覆盖；覆盖前自动备份当前配置。</summary>
        private void ImportBackup()
        {
            if (layoutBackupPanel.Busy) return;
            string filePath = PathPickerDialog.Pick(new PathPickerOptions
            {
                Title = "导入备份包",
                Hint = "展开文件夹，选中之前导出的 .ambak 备份包；校验通过后还会再确认一次。",
                Mode = PathPickerMode.OpenFile,
                ConfirmText = "下一步",
                Extensions = new string[] { ".ambak" }
            });
            if (filePath == null || !BeginPackage("正在校验备份包…")) return;
            AppConfig current = config;
            AppConfig localPaths = new AppConfig
            {
                ManageRootPath = config.ManageRootPath,
                FolderStorePath = config.FolderStorePath,
                FileStorePath = config.FileStorePath,
                ResourceStorePath = config.ResourceStorePath
            };
            CopyResourceStoreLocations(config, localPaths);
            AppConfig imported = null;
            int droppedDesktop = 0;
            RunPackageStep(delegate
            {
                imported = AppConfig.ImportFrom(filePath);
                if (imported == null) return "备份包无效或已损坏，未导入。";
                string error = imported.PrepareAmbakImport(localPaths, out droppedDesktop);
                return error == null ? null : "未导入：" + error;
            }, delegate
            {
                if (!ConfirmDialog.Show("导入备份包",
                    "导入将整库覆盖当前配置（分类、收录条目、网址、排序、桌面备份清单）。\n" +
                    "存储位置会保留本机设置。" +
                    (droppedDesktop > 0 ? "\n有 " + droppedDesktop + " 条桌面收纳记录不属于当前收纳目录，将被忽略。" : "") +
                    "\n导入前会自动备份当前配置。", "导入", "取消"))
                {
                    EndPackage("已取消导入，当前配置未更改。", false);
                    return;
                }
                string bak = null;
                int migratedFiles = 0;
                layoutBackupPanel.SetPackageStatus("正在备份当前配置并导入…", false);
                RunPackageStep(delegate
                {
                    bak = current.BackupSnapshot();
                    if (bak == null) return "无法备份当前配置，已中止导入。";
                    migratedFiles = imported.MigrateSoftwareFilesToResources().Count;
                    return imported.Save("import.ambak") ? null : "导入未保存：" + imported.DatabaseError;
                }, delegate
                {
                    config = imported;
                    BindDatabaseErrors();
                    InvalidateAddedIndex();   // 整库覆盖：旧索引对应旧 config，必须重建
                    scanner = new Scanner(config);
                    organizer = new DesktopOrganizer(config);
                    currentCategory = contentMode == SidebarControl.ContentMode.Website ? "全部资源" : "全部软件";
                    currentCollection = null;
                    collectionEntered = true;
                    revealActiveCollection = false;
                    RebuildSidebar();
                    sidebar.SetActive(currentCategory);
                    RestoreViewToggle(GetCategoryGridMode(currentCategory));
                    grid.GridMode = GetCategoryGridMode(currentCategory);
                    SyncHeaderStrip();
                    addBtn.Visible = !settingsOpen;
                    SyncAddButtonState();
                    LayoutControls();
                    ReloadLibrary();
                    BindSettingsPage();
                    EndPackage("备份包已导入。", false);
                    StartAutoScan();
                    MessageDialog.Show("导入完成，已还原至备份包状态。"
                        + (migratedFiles > 0 ? "\n软件页面只收录软件：备份包中 " + migratedFiles + " 个文件/文件夹已放到资源页面（磁盘位置不变）。" : "")
                        + "\n原配置已备份至：\n" + bak, "导入备份包",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
            });
        }

        /// <summary>换列表后统一刷新：后台重扫（完成后自行刷新网格与图标），UI 线程不再同步扫描。</summary>
        private void ReloadLibrary()
        {
            StartScan(false);
        }

        /// <summary>
        /// 从设置页运行自测：在独立子进程里执行，绝不在主进程改写全局数据目录。
        /// 自测期间主程序仍可正常收纳/导入，不会把用户文件搬进随后被删除的临时目录。
        /// </summary>
        private void RunSelfTestFromUi()
        {
            if (selfTestRunning) return;
            selfTestRunning = true;
            settingsPage.SetSelfTestRunning(true);
            ShowStatusBar("正在运行自测…", 0, 0);
            string log = Path.Combine(Paths.DataDir, "selftest.log");
            DateTime startedAt = DateTime.UtcNow;
            try { if (File.Exists(log)) File.Delete(log); } catch { }
            ThreadPool.QueueUserWorkItem(delegate
            {
                int pass = -1, total = 0;
                try
                {
                    System.Diagnostics.ProcessStartInfo info = new System.Diagnostics.ProcessStartInfo();
                    info.FileName = Application.ExecutablePath;
                    info.Arguments = "--selftest";
                    info.UseShellExecute = false;
                    info.CreateNoWindow = true;
                    info.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
                    using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(info))
                    {
                        if (!process.WaitForExit(300000))
                        {
                            try { process.Kill(); } catch { }
                            pass = -1;
                        }
                        else
                        {
                            try
                            {
                                // 即使旧日志删除失败，也只接受本次启动后写入的内容，避免把上次结果当成本次结果。
                                FileInfo current = new FileInfo(log);
                                string text = current.Exists && current.LastWriteTimeUtc >= startedAt.AddSeconds(-2)
                                    ? File.ReadAllText(log) : string.Empty;
                                System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(
                                    text, "用例通过\\s+(\\d+)/(\\d+)");
                                if (match.Success)
                                {
                                    pass = int.Parse(match.Groups[1].Value);
                                    total = int.Parse(match.Groups[2].Value);
                                }
                            }
                            catch (Exception ex) { Paths.LogError(ex); pass = -1; }
                        }
                    }
                }
                catch (Exception ex) { Paths.LogError(ex); }
                RunOnUi((Action)delegate
                {
                    selfTestRunning = false;
                    // 结果写在设置页「运行自测」一行的说明里，不再弹出提示框
                    string result = pass < 0 ? "自测运行异常或超时，详见 error.log。"
                        : total == 0 ? "自测进程已结束，但未读到通过数，详见 selftest.log。"
                        : "上次结果：通过 " + pass + "/" + total + "，详见 selftest.log。";
                    settingsPage.SetSelfTestResult(result, pass < 0 || total == 0 || pass != total);
                    settingsPage.SetSelfTestRunning(false);
                    HideStatusBar();
                    // 已经退出设置页时看不到那一行：在底部状态条再提示一次（几秒后自动消失）；设置页打开时状态条被盖住，不提示
                    if (!settingsOpen)
                        ShowNotice("自测" + (result.StartsWith("上次结果：") ? "完成，" + result.Substring(5) : "：" + result));
                });
            });
        }
        // ===== 设置页 =====

        /// <summary>进入设置页：隐藏主内容区控件，设置页铺满标题行以下区域。</summary>
        private void OpenSettings()
        {
            OpenSettingsSection(settingsPage.Section);
        }

        /// <summary>直达指定目录时先选中再显示，避免短暂唤醒上次打开的面板。</summary>
        private void OpenSettingsSection(SettingsPage.SettingsSection section)
        {
            if (settingsOpen) { settingsPage.SelectSection(section); return; }
            if (settingsPage.Busy)
            {
                importTip.Show("正在处理桌面文件，请在操作完成后打开设置。", this, settingsBtn.Left, settingsBtn.Bottom, 3500);
                return;
            }
            if (!TryLeaveCollectionEdit()) return;
            DiscardAddPage();   // 托盘菜单「设置」：放弃正在进行的添加；主内容区马上又要隐藏，不必先恢复
            DiscardCoverPage();   // 同样放弃正在进行的选封面
            settingsOpen = true;
            HideImageViewer();   // 查看器/播放器属于列表区域，进入设置页前先退出
            HideTextViewer();
            HideArchiveViewer();
            HideVideoPlayer();
            HideMusicPlayer();   // 只收起完整播放器，音乐继续播放；返回后由迷你播放器接管
            settingsPage.SelectSection(section);
            // 重新进入时清掉上次的扫描结果提示；扫描回调丢失时也不让「正在扫描」一直卡住
            if (!scanRunning) settingsRescan = false;
            settingsPage.SetRescanState(settingsRescan
                ? SettingsPage.RescanState.Running : SettingsPage.RescanState.Idle);
            BindSettingsPage();
            settingsPage.ScrollToTop();
            SetMainContentVisible(false);
            settingsBtn.Visible = false;
            settingsPage.Visible = true;
            settingsPage.BringToFront();
            LayoutControls();
            Invalidate();
        }

        /// <summary>退出设置页：按当前内容模式与分类恢复主内容区控件。</summary>
        private void CloseSettings()
        {
            if (!settingsOpen) return;
            if (settingsPage.Busy) return;   // 备份、恢复或撤销还在进行：完成前不离开设置页
            settingsOpen = false;
            settingsPage.Visible = false;
            settingsBtn.Visible = true;
            // 恢复或撤销可能移除了原集合，查询主列表前先校验过滤范围。
            if (currentCollection != null)
            {
                ResourceCollection current = FindCollectionByKey(currentCollection);
                if (!CanShowCollectionSidebar || current == null || current.Parent != currentCategory)
                {
                    currentCollection = null;
                    collectionEntered = true;
                    revealActiveCollection = false;
                }
            }
            SetMainContentVisible(true);
            LayoutControls();
            RefreshGrid();   // 开关可能改变了条目可见性，返回时同步刷新
            Invalidate();
        }

        /// <summary>主内容区控件显隐：设置页打开时整体隐藏，关闭时按模式/分类恢复。</summary>
        private void SetMainContentVisible(bool show)
        {
            sidebar.Visible = show;
            grid.Visible = show;
            search.Visible = show;
            bool miniFits = miniMusic.Width >= Dpi(190);
            if (show && !miniFits) PauseMusicIfUnreachable();
            miniMusic.Visible = show && miniFits;
            countLabel.Visible = show;
            organizeBtn.Visible = show;
            viewToggle.Visible = show;
            toggleLabel.Visible = show;
            addBtn.Visible = show;
            SyncAddButtonState();   // 「全部资源」等只读分类下置灰并提示，而不是消失
            if (collectionSidebar != null)
            {
                collectionSidebarShown = show && CanShowCollectionSidebar;
                collectionSidebar.Visible = collectionSidebarShown;
            }
            if (!show && collectionInfo != null) collectionInfo.Visible = false;
            SyncHeaderStrip();
        }

        /// <summary>把当前配置回填到设置页（开关 + 有序存储位置列表）。</summary>
        private void BindSettingsPage()
        {
            settingsPage.Bind(config.ShowHidden, config.AutoScan,
                config.CloseToTray, ResourceStore.EditableLocations(config), ResourceStore.Normalize(DefaultResourceStoreRoot()));
            if (desktopBackupPanel != null) desktopBackupPanel.Bind(config);
            if (databasePanel != null) databasePanel.SetDatabase(config.Database);   // 配置整体重载后换成新的数据库对象
            RefreshDesktopBackupPanel();   // 清单在配置里：配置重载或刚收纳过之后同步到面板
        }

        /// <summary>
        /// 设置页「添加存储位置」：在路径选择窗口里选文件夹（可以填一个新路径并新建），
        /// 与已有位置重复或互相包含时直接在窗口里提示，选好后加入列表。
        /// </summary>
        private void AddStoreLocationFromSettings()
        {
            string path = PathPickerDialog.Pick(new PathPickerOptions
            {
                Title = "添加存储位置",
                Hint = "选一个文件夹存放导入的资源；也可以在下面输入一个新路径，确认后会新建。",
                Mode = PathPickerMode.Folder,
                ConfirmText = "添加",
                AllowCreateFolder = true,
                Validate = StoreLocationError
            });
            if (path != null) AddStoreLocation(path);
        }

        /// <summary>把 selectedPath 加入存储位置列表后能否通过校验：不能时返回原因，不改动配置。</summary>
        private string StoreLocationError(string selectedPath)
        {
            List<ResourceStoreLocation> normalized;
            return ValidateStoreLocations(StoreLocationsWith(selectedPath), out normalized);
        }

        /// <summary>加入 selectedPath 之后的存储位置列表（已在列表里则重新启用）；不改动配置。</summary>
        private List<ResourceStoreLocation> StoreLocationsWith(string selectedPath)
        {
            string path = NormalizeStoreInput(selectedPath);
            List<ResourceStoreLocation> edited = ResourceStore.EditableLocations(config);
            if (path.Length == 0) return edited;
            if (edited.Count == 0)
                edited.Add(new ResourceStoreLocation(ResourceStore.Normalize(DefaultResourceStoreRoot()), true));
            bool known = false;
            foreach (ResourceStoreLocation location in edited)
            {
                if (!string.Equals(location.Path, path, StringComparison.OrdinalIgnoreCase)) continue;
                location.Enabled = true;
                known = true;
            }
            if (!known) edited.Add(new ResourceStoreLocation(path, true));
            return edited;
        }

        /// <summary>
        /// 把一个文件夹加入存储位置列表并保存：已在列表里则重新启用，否则加到末尾。
        /// 此前没有显式位置（一直在用默认位置）时，先把默认位置作为第一项保留下来：
        /// 否则它会从已知位置里消失，里面已有的资源会被当成库外文件再次扫描收录。
        /// </summary>
        private void AddStoreLocation(string selectedPath)
        {
            if (NormalizeStoreInput(selectedPath).Length == 0) return;
            CommitStoreLocations(StoreLocationsWith(selectedPath));
        }

        /// <summary>
        /// 设置页就地修改存储位置：校验通过后立即保存，最后按实际生效的配置刷新设置页。
        /// 校验失败不改配置并提示原因。保存失败由 AppConfig.Save 统一处理（配置还原为数据库里的值，
        /// 并经 BindDatabaseErrors 提示一次），这里不再重复提示。
        /// </summary>
        private void CommitStoreLocations(List<ResourceStoreLocation> edited)
        {
            List<ResourceStoreLocation> previousLocations = config.ResourceStoreLocations;
            string previousPath = config.ResourceStorePath;
            string error;
            bool changed = ApplyStoreEdits(config, edited, out error);
            if (error != null)
                MessageDialog.Show(this, error, "资源存储位置", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (changed)
            {
                List<ResourceStoreLocation> applied = config.ResourceStoreLocations;
                // 没有数据库会话时保存失败不会自动还原：未落盘的改动仍在内存里，这里手动还原
                if (!config.Save() && ReferenceEquals(config.ResourceStoreLocations, applied))
                {
                    config.ResourceStoreLocations = previousLocations;
                    config.ResourceStorePath = previousPath;
                }
            }
            BindSettingsPage();
        }

        /// <summary>
        /// 校验有序存储位置列表：每项必须是完整路径，不能重复，也不能互相包含。
        /// 通过时返回 null 并给出规范化后的列表（跳过空项）；不通过时返回原因。
        /// </summary>
        private static string ValidateStoreLocations(List<ResourceStoreLocation> locations, out List<ResourceStoreLocation> normalized)
        {
            normalized = new List<ResourceStoreLocation>();
            foreach (ResourceStoreLocation location in locations)
            {
                if (location == null || string.IsNullOrWhiteSpace(location.Path)) continue;
                string path = NormalizeStoreInput(location.Path);
                string error = ValidateStorePath(path, "存储位置");
                if (error != null) return error;
                foreach (ResourceStoreLocation existing in normalized)
                {
                    if (string.Equals(existing.Path, path, StringComparison.OrdinalIgnoreCase))
                        return "存储位置重复：" + path;
                    try
                    {
                        if (FileImport.Within(existing.Path, path) || FileImport.Within(path, existing.Path))
                            return "存储位置不能互相包含：" + existing.Path + " / " + path;
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)) throw;
                        return "存储位置格式无效：" + ex.Message;
                    }
                }
                normalized.Add(new ResourceStoreLocation(path, location.Enabled));
            }
            return null;
        }

        /// <summary>空值表示沿用默认位置；非空必须是完整绝对路径。</summary>
        private static string ValidateStorePath(string path, string label)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                if (!Path.IsPathRooted(path)) return label + "必须是完整绝对路径。";
                string full = Path.GetFullPath(path);
                if (full.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return label + "包含无效字符。";
                return null;
            }
            catch (Exception ex)
            {
                if (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                    return label + "格式无效：" + ex.Message;
                throw;
            }
        }

        /// <summary>规范化存储位置输入：空白视为“沿用默认”，返回空串。</summary>
        private static string NormalizeStoreInput(string text)
        {
            string value = (text ?? string.Empty).Trim();
            return value.Length == 0 ? string.Empty : DesktopOrganizer.NormalizeRoot(value);
        }

        /// <summary>单一路径兼容入口；空值表示沿用默认位置。</summary>
        private static bool ApplyStoreEdits(AppConfig cfg, string resourceText, out string error)
        {
            string resource = NormalizeStoreInput(resourceText);
            List<ResourceStoreLocation> locations = new List<ResourceStoreLocation>();
            if (!string.IsNullOrEmpty(resource)) locations.Add(new ResourceStoreLocation(resource, true));
            return ApplyStoreEdits(cfg, locations, out error);
        }

        /// <summary>校验并保存有序存储位置列表；停用项保留，旧版本字段写入第一个启用位置。</summary>
        private static bool ApplyStoreEdits(AppConfig cfg, List<ResourceStoreLocation> locations, out string error)
        {
            List<ResourceStoreLocation> normalized;
            error = ValidateStoreLocations(locations, out normalized);
            if (error != null) return false;

            string legacy = string.Empty;
            foreach (ResourceStoreLocation location in normalized)
                if (location.Enabled) { legacy = location.Path; break; }

            List<ResourceStoreLocation> current = ResourceStore.EditableLocations(cfg);
            bool same = current.Count == normalized.Count;
            if (same)
                for (int i = 0; i < current.Count; i++)
                    if (current[i].Enabled != normalized[i].Enabled
                        || !string.Equals(current[i].Path, normalized[i].Path, StringComparison.OrdinalIgnoreCase)) { same = false; break; }
            if (same && string.Equals(NormalizeStoreInput(cfg.ResourceStorePath), legacy, StringComparison.OrdinalIgnoreCase)) return false;

            cfg.ResourceStoreLocations = normalized;
            cfg.ResourceStorePath = legacy;
            return true;
        }

        // ===== 桌面快捷方式 =====
        // 「应用中心」桌面快捷方式的创建已收敛到 DesktopOrganizer.EnsureLauncherShortcutOnDesktop，
        // 与命令行 --tidy-desktop 共用同一实现，避免两处逻辑漂移。

        // ===== 绘制与拖动 =====

        /// <summary>
        /// 背景绘制放入 OnPaintBackground：明暗分层/分隔线属于背景层，
        /// 透明子控件（Label/侧栏）可正确透出，避免系统灰底。
        /// </summary>
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // 背景只有轴对齐的矩形和 1px 直线，不需要抗锯齿：开启时整屏填充要慢数倍，
            // 而透明子控件（侧栏/标签/迷你播放器）每次重绘都会走到这里
            g.SmoothingMode = SmoothingMode.None;
            // 整体背景
            using (SolidBrush b = new SolidBrush(Theme.Background))
                g.FillRectangle(b, ClientRectangle);
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            if (OverlayPageOpen) return;   // 添加页、选封面页铺满标题行以下，标题行只留底色
            // 设置页铺满标题行以下的整个窗口：标题行与右侧同底色，只把设置页左侧目录的底色和分隔线向上延伸到窗口顶边
            if (settingsOpen)
            {
                int navWidth = settingsPage.NavWidth;
                int titleRow = Dpi(Theme.TitleRowHeight);
                using (SolidBrush nb = new SolidBrush(Theme.SidebarBg))
                    g.FillRectangle(nb, new Rectangle(0, 0, navWidth, titleRow));
                // 与下方设置页目录同一条边界：边界线 + 内侧投影，保证标题行这一段不断开
                Draw.DrawRailEdge(g, new Rectangle(0, 0, navWidth, titleRow), DpiHelper.ForControl(this), true);
                return;
            }

            // 侧栏低半档、内容区居中、顶栏与卡片更亮，结构线只辅助分界
            int sidebarWidth = Dpi(sidebar.CurrentWidth);
            using (SolidBrush sb = new SolidBrush(Theme.SidebarBg))
                g.FillRectangle(sb, new Rectangle(0, 0, sidebarWidth, ClientSize.Height));
            Rectangle topBar = new Rectangle(sidebarWidth, 0,
                ClientSize.Width - sidebarWidth, Dpi(Theme.TopBarHeight));
            using (SolidBrush tb = new SolidBrush(Theme.TopBarBg))
                g.FillRectangle(tb, topBar);

            // 仅以 1px 分隔线划区，避免渐变和投影造成视觉噪音
            using (Pen p1 = new Pen(Theme.Separator, 1))
                g.DrawLine(p1, sidebarWidth, Dpi(Theme.TopBarHeight) - 1, ClientSize.Width, Dpi(Theme.TopBarHeight) - 1);

            // 侧栏右缘的边界线与内侧投影由 SidebarControl 自己画（它覆盖整列高度，且要按集合栏显隐切换形态）
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // 设置页打开时标题由页面自身绘制，标题行不再重复绘制应用名
            if (settingsOpen || OverlayPageOpen) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // 标题：顶栏行1（标题行）
            using (SolidBrush br = new SolidBrush(Theme.TextPrimary))
                Draw.DrawStringLeft(g, "应用中心", Theme.WindowTitleFont, br, new Rectangle(Dpi(sidebar.CurrentWidth) + Dpi(16), 0, Dpi(128), Dpi(Theme.TitleRowHeight)));

            // ===== 内容区底部留白：与左右侧栏底部按钮栏同高，并显示当前集合名称与数量 =====
            Rectangle footer = ContentFooterRect();
            if (footer.IsEmpty) return;
            bool databasePaging = LayoutDatabasePaging(footer);
            if (PaintSelectionFooter(g, footer))
            {
                if (databasePaging) PaintDatabasePaging(g);
                return;
            }
            if (databasePaging) PaintDatabasePaging(g);
            if (collectionSidebar == null || !collectionSidebar.Visible
                || !collectionEntered || SearchActive) return;
            string name = "全部";
            if (currentCollection != null)
            {
                ResourceCollection c = FindCollectionByKey(currentCollection);
                if (c == null) return;
                name = CollectionKeys.DisplayPath(currentCollection);
            }
            // 有集合上下文时才绘制分隔线与文案，其余情况保持纯留白
            using (Pen p = new Pen(Theme.Separator, 1))
                g.DrawLine(p, footer.X + Dpi(14), footer.Y, footer.Right - Dpi(14), footer.Y);
            int labelRight = footer.Right - Dpi(16);
            if (databasePaging && !databasePrevious.IsEmpty) labelRight = databasePrevious.Left - Dpi(12);
            using (SolidBrush tb = new SolidBrush(Theme.TextSecondary))
                Draw.DrawStringLeft(g, name + " · " + shownApps.Count + " 项",
                    Theme.CaptionFont, tb,
                    new Rectangle(footer.X + Dpi(16), footer.Y, Math.Max(0, labelRight - footer.X - Dpi(16)), footer.Height));
        }

        /// <summary>内容区底部留白区域：高度与左右侧栏底部按钮栏一致；窗口过矮时返回空。</summary>
        private Rectangle ContentFooterRect()
        {
            int footerTop = ClientSize.Height - Dpi(ContentFooterH);
            int sb = Dpi(sidebar.CurrentWidth);
            int colW = collectionSidebar != null && collectionSidebarShown ? Dpi(collectionSidebar.CurrentWidth) : 0;
            int contentX = sb + colW;
            int contentW = ClientSize.Width - contentX;
            if (contentW <= 0 || footerTop <= Dpi(Theme.TopBarHeight)) return Rectangle.Empty;
            return new Rectangle(contentX, footerTop, contentW, Dpi(ContentFooterH));
        }

        /// <summary>刷新底部留白文案（集合名称/数量变化时只重绘该区域）。</summary>
        private void InvalidateContentFooter()
        {
            Rectangle r = ContentFooterRect();
            if (!r.IsEmpty) Invalidate(r);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (HandleDatabasePaging(e)) return;
            TryDrag(e.Button, e.X, e.Y);
            base.OnMouseDown(e);
        }

        /// <summary>
        /// 无边框窗口拖动：顶栏空白区（除搜索/开关/按钮等交互控件）与侧栏空白区均可拖动。
        /// 配合 MakeDraggable 递归绑定子控件，避免子控件吞噬鼠标消息导致无法拖动。
        /// </summary>
        private void TryDrag(MouseButtons btn, int x, int y)
        {
            if (btn != MouseButtons.Left) return;
            if (IsFormMaximized || playerFullscreen) return;
            bool inTopBar = y < Dpi(Theme.TopBarHeight);
            bool inSidebar = x <= Dpi(sidebar.CurrentWidth) && y >= Dpi(Theme.TopBarHeight);
            if (!inTopBar && !inSidebar) return;
            // 顶栏内：命中搜索框、视图切换、操作按钮、窗口按钮时不拖动
            if (inTopBar && HitsTopBarControl(x, y)) return;
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }

        /// <summary>顶栏内是否命中交互控件（搜索/视图切换/操作按钮/窗口按钮），命中处点击不转发为窗体拖动。</summary>
        private bool HitsTopBarControl(int x, int y)
        {
            Control[] hits = new Control[]
            {
                search, miniMusic, viewToggle, toggleLabel, organizeBtn, addBtn, settingsBtn, minBtn, maxBtn, closeBtn
            };
            // 控件外扩一圈才判定为命中：紧贴控件边缘的空白仍可拖动，避免误触把窗口拖走。
            // 外扩量按 DPI 换算，高缩放下保护范围与控件尺寸同比例放大。
            int pad = Dpi(4);
            for (int i = 0; i < hits.Length; i++)
            {
                Control c = hits[i];
                if (c == null || !c.Visible) continue;
                Rectangle r = new Rectangle(c.Left - pad, c.Top - pad, c.Width + pad * 2, c.Height + pad * 2);
                if (r.Contains(x, y)) return true;
            }
            return false;
        }

        /// <summary>递归为窗体所有子控件绑定拖动转发（排除交互控件本身的点击区域）。</summary>
        private void MakeDraggable(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                // 交互控件不转发（避免吞掉自身点击）；侧栏/网格自身处理点击，不参与拖动转发
                // 查看器/播放器/集合面板在（全屏时）铺满拖动区：不转发拖动，否则其内的
                // 「返回」按钮、单击暂停、双击退全屏都会被系统移动循环吞掉
                if (c is RoundButton || c is IconButton || c is ToggleSwitch || c is SearchField
                    || c is IosProgressBar || c is CheckedListBox || c is TextBox
                    || c is SidebarControl || c is AppGridControl || c is SettingsPage
                    || c is ImageViewerControl || c is VideoPlayerControl || c is MusicPlayerControl || c is MiniMusicPlayerControl
                    || c is TextViewerControl || c is ArchiveViewerControl
                    || c is CollectionInfoPanel || c is CollectionSidebar || c is ListHeaderStrip)
                    continue;
                c.MouseDown += delegate(object s, MouseEventArgs e)
                {
                    Point p = c.PointToScreen(new Point(e.X, e.Y));
                    Point f = PointToClient(p);
                    TryDrag(e.Button, f.X, f.Y);
                };
                MakeDraggable(c);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (playerFullscreen && videoPlayer.Visible)
            {
                if (keyData == Keys.Escape) { OnVideoCloseRequested(); return true; }
                // 播放器已处理左右切换。剩下的方向键和 Tab 不能让 WinForms 把焦点移到背后。
                Keys navigation = keyData & ~Keys.Shift;
                if (navigation == Keys.Tab || navigation == Keys.Up || navigation == Keys.Down
                    || navigation == Keys.Left || navigation == Keys.Right
                    || keyData == (Keys.Control | Keys.F) || keyData == (Keys.Control | Keys.V)) return true;
                return base.ProcessCmdKey(ref msg, keyData);
            }
            // 选封面页打开时，按键先由页面自己处理（Esc、回车、退格）；到这里的只剩主窗口的快捷键，
            // 它们作用的是被页面盖住的内容（搜索框、粘贴封面、粘贴导入……），一律不响应。
            if (coverPage != null)
            {
                if (keyData == Keys.Escape) { coverPage.Close(); return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (settingsOpen)
            {
                if (keyData == Keys.Escape) { CloseSettings(); return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (keyData == Keys.Escape && collectionSidebar != null && collectionSidebar.IsInternalDragActive)
            {
                collectionSidebar.CancelInternalDrag();
                return true;
            }
            // 点击分类/集合行后焦点落在侧栏：Enter 启动、Delete 移除仍然作用于网格，
            // 否则「点分类 → Enter 启动 / Delete 移除」这套既有操作会因为焦点转移而失效
            if ((keyData == Keys.Return || keyData == Keys.Delete) && RailHasFocus()
                && grid != null && grid.Visible && grid.HandleKey(keyData)) return true;
            if (keyData == (Keys.Control | Keys.F) && search.Visible)
            {
                search.FocusInput();
                return true;
            }
            // 防抖期间 shownApps 仍是旧结果，取首项或转移焦点前先应用当前输入。
            if (search != null && search.ContainsFocus && (keyData == Keys.Down || (keyData == Keys.Return && SearchActive)))
            {
                if (!FlushPendingSearch() || shownApps.Count == 0) return true;
                if (textViewer.Visible && SearchActive)
                {
                    string firstKey = shownApps[0].Key;
                    if (!textViewer.ConfirmLeave()) return true;
                    HideTextViewer();
                    // 保存对话框期间可能收到扫描结果，不能误打开替换后的首项。
                    if (shownApps.Count == 0 || (keyData == Keys.Return && shownApps[0].Key != firstKey)) return true;
                }
                if (keyData == Keys.Return) OnLaunch(shownApps[0]);
                else
                {
                    // 关键词未变时不会重新过滤，先收起覆盖结果的查看器，保留刚才的选择。
                    if (!grid.Visible && SearchActive) HideOtherViewers(null);
                    if (grid.Visible) grid.FocusSearchResults();
                }
                return true;
            }
            // Ctrl+V：集合信息页编辑态粘贴剪贴板图片作为封面（焦点在名称/简介输入框时按普通文本粘贴）
            if (keyData == (Keys.Control | Keys.V) && collectionInfo != null && collectionInfo.IsEditing
                && !collectionInfo.IsTextInputFocused && !(search != null && search.ContainsFocus))
            {
                collectionInfo.PasteCover();
                return true;
            }
            if (keyData == (Keys.Control | Keys.V) && PasteImportFiles()) return true;
            // Ctrl+C / Ctrl+X：网格内复制/剪切选中条目的实体文件（可在资源管理器/桌面/聊天窗口粘贴）
            // 焦点在侧栏时同样生效：点击分类后不打断「点分类 → Ctrl+C 复制」
            if ((keyData == (Keys.Control | Keys.C) || keyData == (Keys.Control | Keys.X))
                && (grid.Focused || RailHasFocus()) && grid.SelectedApps.Count > 0)
            {
                PutItemsOnClipboard(grid.SelectedApps, keyData == (Keys.Control | Keys.X));
                return true;
            }
            // Esc：页内编辑先取消编辑；再清空搜索；最后按集合层级回退
            if (keyData == Keys.Escape && addPage != null)
            {
                CloseAddPage();
                return true;
            }
            if (keyData == Keys.Escape && collectionInfo != null && collectionInfo.IsEditing)
            {
                collectionInfo.CancelEdit();   // 取消编辑 / 新建，回到原来的内容
                return true;
            }
            if (keyData == Keys.Escape && search != null && !string.IsNullOrEmpty(search.Text))
            {
                search.Text = string.Empty;   // 触发 TextChanged → RefreshGrid
                return true;
            }
            if (keyData == Keys.Escape && search != null && search.ContainsFocus && archiveViewer != null && archiveViewer.Visible)
            {
                HideArchiveViewer();
                if (grid.Visible) grid.Focus();
                return true;
            }
            // Esc：集合内容内先回到信息页；信息页再回到「全部」，符合「一处撤销」的直觉
            if (keyData == Keys.Escape && collectionSidebar != null && collectionSidebar.Visible
                && (currentCollection != null || !collectionEntered))
            {
                if (collectionEntered)
                {
                    collectionEntered = false;
                }
                else
                {
                    currentCollection = null;
                    collectionEntered = true;
                    revealActiveCollection = false;
                    collectionSidebar.SetActive(string.Empty);
                }
                RefreshGrid();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
