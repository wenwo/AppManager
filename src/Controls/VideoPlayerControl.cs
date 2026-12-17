using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace AppManager.Controls
{
    /// <summary>
    /// 应用内视频播放器：双击视频后替换列表区域播放（窗口其余部分不变）。
    /// 外观沿用主界面浅色卡片风格：顶栏仅「返回」，中间为黑色圆角视频卡片 + 深色悬浮操作条，
    /// 底部为平铺信息栏（文件名 + 当前/总数），与侧边栏底栏一致；
    /// 操作条为 上一张/播放暂停/进度条/时间/下一张/静音，Esc/返回退出，←/→ 切换视频，空格播放暂停，
    /// 滚轮调音量，单击视频区暂停/播放，双击视频区请求全屏（由主窗体切换窗体状态）。
    /// 播放内核为 libmpv（mpv 官方 C 客户端库，内置 FFmpeg）：格式/字幕/音轨/硬件解码均由 mpv 处理，
    /// 画面经 wid 选项嵌入本控件的子窗口渲染；组件缺失或解码失败时只展示占位文案，不再转外部播放器。
    /// </summary>
    public class VideoPlayerControl : Control
    {
        public event Action PlaybackStarting;
        /// <summary>请求退出播放器（Esc / 返回按钮），由主窗体恢复列表。</summary>
        public event Action CloseRequested;
        /// <summary>双击视频区：请求切换全屏（主窗体负责窗体状态与布局）。</summary>
        public event Action FullscreenRequested;
        /// <summary>右键当前视频资源：路径 + 屏幕坐标，由主窗体构建资源菜单。</summary>
        public event Action<string, Point> ResourceContextRequested;

        // 播放序列
        private List<string> paths = new List<string>();
        private int index;
        private bool loadFailed;        // 当前视频无法播放（展示占位文案）
        private string failText = "无法播放此视频";

        // libmpv 播放内核与渲染宿主
        private VideoHost host;         // 画面宿主子窗口：mpv 通过 wid 直接渲染到该窗口
        private MpvEngine mpv;          // 首次播放时惰性创建，随控件一起销毁
        private bool mpvUnavailable;    // 初始化失败（缺 DLL/初始化报错），后续不再重试

        // 播放状态
        private bool playing;
        private bool seeking;           // 拖动进度条中，暂停轮询回写位置
        private Action<double> seekSink; // 实际提交 seek 的入口；拖动期间只更新预览，松开后调用一次
        private bool fileLoaded;        // 已收到 MPV_EVENT_FILE_LOADED
        private bool eofReached;        // 播放到结尾（keep-open 停在最后一帧）
        private double duration;        // 当前媒体时长（秒），0 表示未知
        private double position;        // 当前播放位置（秒）
        private DateTime loadDeadline;  // 打开后超过该时刻仍未加载成功视为失败
        private DateTime voCheckAt;     // 加载完成后到该时刻仍在播放却没有画面，视为视频输出失败
        private bool voChecked;         // 当前文件已复核过视频输出
        private readonly Timer pollTimer = new Timer { Interval = 400 };

        // 界面按钮悬停/按下态：-1 无；0 上一张 1 播放/暂停 2 下一张 3 返回 4 静音
        private int hover = -1;
        private int press = -1;

        // 界面按钮几何：OnPaint 布局后缓存，命中测试与绘制共用
        private Rectangle backRect;
        private Rectangle videoCardRect;
        private Rectangle infoBarRect;
        private Rectangle hintRect;       // 顶栏右侧的音量提示位（文件名/序号已移至底部信息栏）
        private Rectangle pillRect;
        private Rectangle prevRect, playRect, seekRect, timeRect, nextRect, volRect;
        private Rectangle volSliderRect;   // 音量滑块：静止显示音量等级，按住拖动调节
        private bool volDrag;              // 正在拖动音量滑块

        // 音量：本地缓存（0-100），滚轮/静音按钮变更并同步到 mpv；volUntil 控制音量提示条的显示时限
        private int volume = 50;
        private bool muted;
        private DateTime volUntil = DateTime.MinValue;

        // 单击视频区暂停/双击全屏：单击先挂起，超过系统双击间隔仍无第二击才触发暂停，
        // 第二击在间隔内则由 OnMouseDoubleClick 接管为全屏（避免双击时误触发一次暂停）
        private readonly Timer clickTimer = new Timer();
        private bool videoPress;

        // 全屏播放：方角黑底 + 单条深色底栏，画面区铺满客户区
        private bool fullscreen;
        private Rectangle fullscreenBarRect;

        /// <summary>当前播放的视频；无内容时为 null。</summary>
        public string CurrentPath
        {
            get { return paths.Count > 0 && index >= 0 && index < paths.Count ? paths[index] : null; }
        }

        private static readonly Color Bg = Theme.Background;                    // 与主界面一致的浅色底
        private static readonly Color VideoBg = Color.FromArgb(20, 20, 22);    // 视频卡片内部黑底
        private static readonly Color TextWhite = Color.White;
        private static readonly Color TextDim = Color.FromArgb(160, 255, 255, 255);
        private int TopBarH { get { return Dpi(44); } }
        private int PillH { get { return Dpi(40); } }
        private int ChromePad { get { return Dpi(16); } }       // 视频卡片与内容区之间的留白
        private int CardGap { get { return Dpi(12); } }         // 视频卡片 / 操作条 / 信息栏之间的间距
        private int InfoBarH { get { return Dpi(44); } }        // 底部信息栏高度（与侧边栏底栏一致）
        private int FullscreenBarH { get { return Dpi(48); } }  // 全屏底栏高度（返回/进度/时间/音量合并为一条）
        private int VideoRadius { get { return Dpi(14); } }     // 视频卡片圆角

        /// <summary>全屏播放模式；主窗体切换窗体状态时同步设置，退出全屏恢复卡片形态。</summary>
        public bool Fullscreen
        {
            get { return fullscreen; }
            set
            {
                if (fullscreen == value) return;
                fullscreen = value;
                CancelGesture();
                if (host != null) { host.Bounds = VideoArea; ApplyHostRegion(); }
                Invalidate();
            }
        }

        private int Dpi(int value)
        {
            return DpiHelper.Scale(value, DpiHelper.ForControl(this));
        }

        public VideoPlayerControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Bg;
            TabStop = true;
            Visible = false;
            seekSink = delegate(double seconds)
            {
                MpvEngine p = mpv;
                if (p != null && p.Seek(seconds) && seconds < duration) eofReached = false;
            };
            pollTimer.Tick += OnPoll;
            clickTimer.Interval = SystemInformation.DoubleClickTime;
            clickTimer.Tick += delegate { clickTimer.Stop(); TogglePlay(); };   // 间隔内无第二击：按单击处理（暂停/播放）
        }

        /// <summary>视频卡片区：顶栏以下、操作条以上的全部空间（同时是 mpv 渲染宿主的边界）。</summary>
        private Rectangle VideoArea
        {
            get
            {
                if (fullscreen)
                    return new Rectangle(0, 0, Math.Max(0, Width), Math.Max(0, Height - FullscreenBarH));
                int bottom = Height - InfoBarH - CardGap - PillH - CardGap;
                return new Rectangle(ChromePad, TopBarH, Math.Max(0, Width - ChromePad * 2),
                    Math.Max(0, bottom - TopBarH));
            }
        }

        /// <summary>打开一组视频并定位到指定下标；外部负责显隐切换。</summary>
        public void Open(List<string> videoPaths, int startIndex)
        {
            paths = videoPaths ?? new List<string>();
            if (paths.Count == 0) { RequestClose(); return; }
            index = Math.Min(Math.Max(startIndex, 0), paths.Count - 1);
            Visible = true;
            EnsureEngine();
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

        // ===== 播放内核 =====

        /// <summary>
        /// 惰性创建渲染宿主与 libmpv 实例：避免未使用播放器时也常驻内存。
        /// 初始化失败（如缺少 libmpv-2.dll）置 mpvUnavailable，打开时只显示占位文案。
        /// </summary>
        private bool EnsureEngine()
        {
            if (mpv != null) return true;
            if (mpvUnavailable) return false;
            try
            {
                if (host == null)
                {
                    host = new VideoHost();
                    Controls.Add(host);
                    IntPtr h = host.Handle;   // 先建句柄，供 mpv 以 wid 方式嵌入渲染
                }
                host.Bounds = VideoArea;
                ApplyHostRegion();
                host.Visible = true;
                mpv = new MpvEngine(host.Handle);
                mpv.SetVolume(volume);
                mpv.SetMute(muted);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("libmpv 初始化失败: " + ex.Message);
                mpvUnavailable = true;
                if (host != null) { Controls.Remove(host); host.Dispose(); host = null; }
                mpv = null;
                return false;
            }
        }

        /// <summary>视频宿主按卡片圆角裁切：宿主是子窗口，不裁角会用黑色矩形盖住卡片圆角。</summary>
        private void ApplyHostRegion()
        {
            if (host == null || host.Width <= 0 || host.Height <= 0) return;
            Region old = host.Region;
            if (fullscreen) host.Region = null;   // 全屏方角铺满，不再裁圆角
            else
                using (GraphicsPath p = Draw.RoundedPath(new Rectangle(0, 0, host.Width, host.Height), VideoRadius))
                    host.Region = new Region(p);
            if (old != null) old.Dispose();
        }

        /// <summary>加载当前视频并自动播放；失败进入占位态（不再回退外部播放器）。</summary>
        private void LoadCurrent()
        {
            CancelGesture();
            loadFailed = false;
            fileLoaded = false;
            voChecked = false;
            eofReached = false;
            duration = 0;
            position = 0;
            playing = false;
            string path = paths[index];
            if (mpv == null || !File.Exists(path))
            {
                MarkFailed(mpv == null ? "播放组件不可用（缺少 libmpv-2.dll）" : "文件不存在");
                return;
            }
            try
            {
                mpv.LoadFile(path);
                if (!mpv.SetPause(false)) { MarkFailed("无法开始播放，请重新打开视频"); return; }
                loadDeadline = DateTime.UtcNow.AddSeconds(12);
                pollTimer.Start();
                if (host != null) host.Visible = true;
                Invalidate();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("加载视频失败: " + ex.Message);
                MarkFailed("无法播放此视频");
            }
        }

        /// <summary>进入失败占位态：停止轮询并遮住画面宿主，与图片查看器的占位处理一致。</summary>
        private void MarkFailed(string text)
        {
            loadFailed = true;
            failText = text;
            pollTimer.Stop();
            CancelGesture();
            volUntil = DateTime.MinValue;   // 失败后不再显示音量提示，避免停在画面上
            fileLoaded = false;
            position = duration = 0;
            playing = false;
            eofReached = false;
            if (mpv != null) { try { mpv.Stop(); } catch { } }
            if (host != null) host.Visible = false;
            Invalidate();
        }

        /// <summary>轮询播放状态/进度；mpv 事件（加载完成/解码失败）也在同一轮询中排空。</summary>
        private void OnPoll(object sender, EventArgs e)
        {
            MpvEngine p = mpv;
            if (p == null) return;
            try
            {
                bool loaded = false;
                bool endError = false;
                p.DrainEvents(ref loaded, ref endError);
                if (endError) { MarkFailed("无法播放此视频（解码失败）"); return; }
                if (loaded && !fileLoaded)
                {
                    fileLoaded = true;
                    voCheckAt = DateTime.UtcNow.AddSeconds(3);
                    Action starting = PlaybackStarting;   // 文件已成功加载才暂停音乐；加载/解码失败不触发
                    if (starting != null) starting();
                }
                if (!fileLoaded)
                {
                    if (DateTime.UtcNow > loadDeadline) { MarkFailed("无法播放此视频（解码超时）"); return; }
                }
                else
                {
                    double d;
                    if (p.TryGetDouble("duration", out d) && d > 0 && !double.IsInfinity(d)) duration = d;
                    bool eof;
                    if (p.TryGetFlag("eof-reached", out eof)) eofReached = eof;
                    if (!seeking)
                    {
                        double t;
                        if (eofReached && duration > 0) position = duration;
                        else if (p.TryGetDouble("time-pos", out t) && t >= 0 && !double.IsInfinity(t)) position = t;
                    }
                    bool paused;
                    if (!p.TryGetFlag("pause", out paused)) paused = true;
                    playing = !paused && !eofReached;
                    // 声音已在走、加载后 3 秒仍没有画面：显卡后端起不来，明确提示而不是只放声音。
                    if (!voChecked && playing && position >= 1 && DateTime.UtcNow > voCheckAt)
                    {
                        voChecked = true;
                        if (p.VideoOutputMissing())
                        {
                            Paths.LogError(new InvalidOperationException("视频输出未能初始化（vo=" + MpvEngine.VideoOutputs + "）"));
                            MarkFailed("无法显示画面：视频输出初始化失败，可尝试更新显卡驱动");
                            return;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("读取视频播放状态失败: " + ex.Message);
                MarkFailed("读取播放状态失败，请重新打开视频");
                return;
            }
            DisableHostInput();
            Invalidate();
        }

        /// <summary>播放按钮/空格：加载失败时重试当前项，加载中忽略，已加载时切换播放暂停。</summary>
        private void OnPlayCommand()
        {
            if (mpv == null) return;                    // 内核不可用：无法重试，保留占位提示
            if (loadFailed) { LoadCurrent(); return; }  // 失败后原地重试，不必重建内核
            if (!fileLoaded) return;                    // 正在加载：忽略重复命令
            TogglePlay();
        }

        private void TogglePlay()
        {
            MpvEngine p = mpv;
            if (p == null || !fileLoaded) return;
            if (eofReached)
            {
                if (!p.Seek(0)) return;
                position = 0;
                eofReached = false;
            }
            // 两次操作可能落在同一个轮询间隔内，命令成功后立即同步按钮和下一次操作的依据。
            if (!p.SetPause(playing)) { MarkFailed("无法切换播放状态，请重新打开视频"); return; }
            playing = !playing;
            Action starting = PlaybackStarting;
            if (playing && starting != null) starting();
            Invalidate();
        }

        /// <summary>按 X 坐标更新进度条预览位置；拖动期间不提交 seek，避免连续打断解码。</summary>
        private void UpdateSeekPreview(int x)
        {
            if (duration <= 0) return;
            double t = (x - seekRect.X) / (double)Math.Max(1, seekRect.Width) * duration;
            if (t < 0) t = 0;
            if (t > duration) t = duration;
            position = t;
            Invalidate();
        }

        /// <summary>拖动结束或单击进度条时提交一次定位，避免高频 seek 造成解码花屏和卡顿。</summary>
        private void CommitSeek()
        {
            if (duration <= 0) return;
            Action<double> sink = seekSink;
            if (sink != null) sink(position);
        }

        private void Prev()
        {
            if (paths.Count < 2) return;
            index = (index - 1 + paths.Count) % paths.Count;
            LoadCurrent();
        }

        private void Next()
        {
            if (paths.Count < 2) return;
            index = (index + 1) % paths.Count;
            LoadCurrent();
        }

        // ===== 音量控制 =====

        /// <summary>静音/取消静音；取消时音量为 0 则恢复到可听值，并显示提示条。</summary>
        private void ToggleMute()
        {
            if (loadFailed) return;   // 失败占位下不调整音量，值留给下一项
            if (muted)
            {
                muted = false;
                if (volume <= 0) volume = 40;
            }
            else muted = true;
            MpvEngine p = mpv;
            if (p != null) { try { p.SetMute(muted); p.SetVolume(volume); } catch { } }
            volUntil = DateTime.UtcNow.AddMilliseconds(900);
            Invalidate();
        }

        /// <summary>滚轮调节音量（±5，夹在 0-100），归零视为静音，并显示提示条。</summary>
        private void ChangeVolume(int delta)
        {
            if (loadFailed) return;
            volume = Math.Max(0, Math.Min(100, volume + delta));
            muted = volume <= 0;
            MpvEngine p = mpv;
            if (p != null) { try { p.SetMute(muted); p.SetVolume(volume); } catch { } }
            volUntil = DateTime.UtcNow.AddMilliseconds(900);
            Invalidate();
        }

        /// <summary>音量滑块拖动：按 X 位置换算 0-100，实时同步 mpv 并短提示。</summary>
        private void SetVolumeByX(int x)
        {
            int w = Math.Max(1, volSliderRect.Width);
            int v = (int)Math.Round((x - volSliderRect.X) / (double)w * 100);
            if (v < 0) v = 0;
            if (v > 100) v = 100;
            volume = v;
            muted = volume <= 0;
            MpvEngine p = mpv;
            if (p != null) { try { p.SetMute(muted); p.SetVolume(volume); } catch { } }
            volUntil = DateTime.UtcNow.AddMilliseconds(900);
            Invalidate();
        }

        /// <summary>停止播放（隐藏时自动调用，避免后台继续出声）。</summary>
        private void StopPlayback()
        {
            pollTimer.Stop();
            CancelGesture();
            playing = false;
            eofReached = false;
            fileLoaded = false;
            MpvEngine p = mpv;
            if (p != null) { try { p.Stop(); } catch { } }
        }

        /// <summary>
        /// mpv 若在宿主内自建子窗口，则逐个置为禁用，让鼠标消息回传给本控件；
        /// 宿主本身也已禁用输入，两者配合保证单击/双击/滚轮统一由本控件处理。
        /// </summary>
        private void DisableHostInput()
        {
            if (host == null || !host.IsHandleCreated) return;
            IntPtr child = GetWindow(host.Handle, GW_CHILD);
            while (child != IntPtr.Zero)
            {
                int style = GetWindowLong(child, GWL_STYLE);
                if ((style & WS_DISABLED) == 0)
                    SetWindowLong(child, GWL_STYLE, style | WS_DISABLED);
                child = GetWindow(child, GW_HWNDNEXT);
            }
        }

        // ===== 命中测试 =====

        /// <summary>界面按钮命中：0 上一张 1 播放/暂停 2 下一张 3 返回 4 静音，未命中 -1（进度条区域单独判定）。</summary>
        private int HitButton(Point p)
        {
            if (backRect.Contains(p)) return 3;
            if (paths.Count > 1 && prevRect.Contains(p)) return 0;
            if (mpv != null && playRect.Contains(p)) return 1;
            if (paths.Count > 1 && nextRect.Contains(p)) return 2;
            if (volRect.Contains(p)) return 4;
            return -1;
        }

        /// <summary>进度条命中：操作条内、按钮与时间列之外的横向条带。</summary>
        private bool HitSeek(Point p)
        {
            return duration > 0 && seekRect.Width > 0 && pillRect.Contains(p)
                && p.X >= seekRect.X - Dpi(6) && p.X <= seekRect.Right + Dpi(6);
        }

        // ===== 交互 =====

        private void CancelGesture()
        {
            clickTimer.Stop();
            videoPress = volDrag = seeking = false;
            press = hover = -1;
            if (Capture) Capture = false;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Right)
            {
                CancelGesture();
                RequestResourceContext(PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            clickTimer.Stop();   // 任何新的按下都取消挂起的单击动作（改按按钮/拖动则不触发暂停）
            Capture = true;
            videoPress = VideoArea.Contains(e.Location);
            int btn = HitButton(e.Location);
            if (btn >= 0) { press = btn; Invalidate(); return; }
            if (HitVolumeSlider(e.Location))
            {
                if (loadFailed) return;
                volDrag = true;
                SetVolumeByX(e.X);
                return;
            }
            if (HitSeek(e.Location))
            {
                seeking = true;
                UpdateSeekPreview(e.X);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (volDrag) { SetVolumeByX(e.X); return; }
            if (seeking) { UpdateSeekPreview(e.X); return; }
            int h = HitButton(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
            Cursor = h >= 0 || HitSeek(e.Location) || HitVolumeSlider(e.Location) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            videoPress = false;
            bool dragged = volDrag || seeking;
            if (volDrag) { SetVolumeByX(e.X); volDrag = false; }
            else if (seeking) { UpdateSeekPreview(e.X); seeking = false; CommitSeek(); }
            if (dragged) { Capture = false; return; }
            if (press >= 0)
            {
                int btn = press;
                press = -1;
                Capture = false;
                Invalidate();
                if (HitButton(e.Location) == btn)
                {
                    switch (btn)
                    {
                        case 0: Prev(); break;
                        case 1: OnPlayCommand(); break;
                        case 2: Next(); break;
                        case 3: RequestClose(); break;
                        case 4: ToggleMute(); break;
                    }
                }
                return;
            }
            Capture = false;
        }

        /// <summary>鼠标捕获被系统/其它窗口抢走时结束拖动，避免进度条一直停在拖动态。</summary>
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture) return;
            videoPress = false;
            if (!volDrag && !seeking && press < 0) return;
            volDrag = false;
            seeking = false;
            press = -1;
            Invalidate();
        }

        /// <summary>视频区单击：挂起到双击间隔，仍无第二击才暂停/播放（双击由 OnMouseDoubleClick 接管全屏）。</summary>
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || !videoPress || loadFailed) return;
            if (!VideoArea.Contains(e.Location)) return;
            clickTimer.Start();
        }

        /// <summary>视频区双击：取消挂起的单击暂停，请求切换全屏。</summary>
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || !videoPress || loadFailed) return;
            if (!VideoArea.Contains(e.Location)) return;
            clickTimer.Stop();
            RequestFullscreen();
        }

        private void RequestFullscreen()
        {
            Action h = FullscreenRequested;
            if (h != null) h();
        }

        /// <summary>滚轮调音量：播放器获得焦点即可响应（打开与任意按下都会 Focus）。</summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (loadFailed) return;
            ChangeVolume(e.Delta > 0 ? 5 : -5);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover >= 0) { hover = -1; Invalidate(); }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape: CancelGesture(); RequestClose(); return true;
                // 快捷键优先于挂起的单击：先取消挂起，避免延迟再触发一次暂停/播放
                case Keys.Left: clickTimer.Stop(); Prev(); return true;
                case Keys.Right: clickTimer.Stop(); Next(); return true;
                case Keys.Space: clickTimer.Stop(); OnPlayCommand(); return true;
                // 音量与静音：与滚轮/按钮同一套状态；失败占位下由各方法自身忽略
                case Keys.Up: ChangeVolume(5); return true;
                case Keys.Down: ChangeVolume(-5); return true;
                case Keys.M: if (!IsKeyRepeat(msg)) ToggleMute(); return true;
                // F 等同于双击画面切换全屏；长按不重复切换
                case Keys.F: if (!IsKeyRepeat(msg) && !loadFailed) RequestFullscreen(); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>按键是否来自长按重复（lParam 第 30 位），用于只触发一次的开关类操作。</summary>
        private static bool IsKeyRepeat(Message msg)
        {
            return (msg.LParam.ToInt64() & (1L << 30)) != 0;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (host != null)
            {
                host.Bounds = VideoArea;
                ApplyHostRegion();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) { StopPlayback(); ReleaseEngine(); }   // 关闭播放器即释放 mpv 内核，不常驻到进程退出
        }

        /// <summary>释放 mpv 内核与宿主窗口；下次播放由 EnsureEngine 惰性重建（mpvUnavailable 语义不变）。</summary>
        private void ReleaseEngine()
        {
            MpvEngine engine = mpv;
            VideoHost oldHost = host;
            mpv = null;
            host = null;
            if (oldHost == null) { MpvShutdown.Destroy(engine, null); return; }
            // mpv 要求 wid 窗口在实例销毁前一直有效：先隐藏，内核在后台销毁完再回界面线程释放宿主。
            oldHost.Visible = false;
            MpvShutdown.Destroy(engine, delegate { RetireHost(oldHost); });
        }

        /// <summary>内核销毁后释放旧宿主（可在任意线程调用）；控件已释放时宿主已随父控件销毁，无需处理。</summary>
        private void RetireHost(VideoHost oldHost)
        {
            Action retire = delegate
            {
                if (!IsDisposed && Controls.Contains(oldHost)) Controls.Remove(oldHost);
                oldHost.Dispose();
            };
            if (!InvokeRequired) { retire(); return; }
            try { BeginInvoke(retire); }
            catch (InvalidOperationException) { }   // 句柄已销毁（含 ObjectDisposedException）
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopPlayback();
                clickTimer.Stop();
                pollTimer.Dispose();
                clickTimer.Dispose();
                ReleaseEngine();
                // 子控件（含待释放的旧宿主窗口）随 base.Dispose 销毁，必须等内核先销毁完；退出时最多等 3 秒。
                MpvShutdown.WaitAll(3000);
            }
            base.Dispose(disposing);
        }

        // ===== 绘制 =====

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(fullscreen ? VideoBg : Bg);

            LayoutChrome();
            if (fullscreen)
            {
                if (loadFailed) DrawFailureText(g, VideoArea);
                DrawFullscreenBar(g);
                return;
            }
            DrawVideoCard(g);
            DrawTopBar(g);
            DrawPill(g);
            DrawInfoBar(g);
        }

        private void LayoutChrome()
        {
            if (fullscreen) { LayoutFullscreenChrome(); return; }
            videoCardRect = VideoArea;
            // 顶栏：左侧返回，右侧为音量提示位（文件名/序号在底部信息栏）
            backRect = new Rectangle(ChromePad, Dpi(6), Dpi(76), TopBarH - Dpi(12));
            int hintX = backRect.Right + Dpi(8);
            hintRect = new Rectangle(hintX, 0, Math.Max(0, Width - ChromePad - hintX), TopBarH);

            // 底部信息栏：平铺底栏，高度与侧边栏「新建」底栏一致
            int infoTop = Height - InfoBarH;
            infoBarRect = new Rectangle(0, infoTop, Width, InfoBarH);

            // 底部居中悬浮操作条：上一张/播放暂停/进度条/时间/下一张/音量滑块/静音
            int avail = Math.Max(0, Width - ChromePad * 2);
            int pillW = Math.Min(Dpi(640), avail);
            pillRect = new Rectangle((Width - pillW) / 2, infoTop - CardGap - PillH, pillW, PillH);
            int gap = Dpi(8), inset = Dpi(10);
            int button = Math.Min(Dpi(44), Math.Max(0, (pillW - 2 * gap - 2 * inset - Dpi(48)) / 4));
            if (button < Dpi(20))
            {
                if (seeking || volDrag) CancelGesture();
                pillRect = prevRect = playRect = nextRect = volRect = Rectangle.Empty;
                seekRect = timeRect = volSliderRect = Rectangle.Empty;
                return;
            }
            prevRect = new Rectangle(pillRect.X + gap, pillRect.Y, button, PillH);
            playRect = new Rectangle(prevRect.Right, pillRect.Y, button, PillH);
            volRect = new Rectangle(pillRect.Right - gap - button, pillRect.Y, button, PillH);

            // 按总时长预留两列，跨小时不跳动。空间紧张时先收起音量滑块，再收起时间，保留可拖动的进度条。
            string total = FmtTime(duration);
            int timeW = Math.Max(Dpi(duration >= 3600 ? 120 : 96),
                TextRenderer.MeasureText(total + " / " + total, Theme.CaptionFont, Size.Empty, TextFormatFlags.SingleLine).Width);
            int seekX = playRect.Right + inset;
            int room = volRect.Left - button - inset - seekX;
            if (room < timeW + Dpi(48)) timeW = 0;
            int sliderW = Math.Min(Dpi(72), room - timeW - 2 * gap - Dpi(96));
            bool showSlider = timeW > 0 && sliderW >= Dpi(40);
            Rectangle oldSlider = volSliderRect, oldSeek = seekRect;
            volSliderRect = showSlider ? new Rectangle(volRect.Left - gap - sliderW,
                pillRect.Y + (PillH - Dpi(20)) / 2, sliderW, Dpi(20)) : Rectangle.Empty;
            int nextRight = showSlider ? volSliderRect.Left - gap : volRect.Left;
            nextRect = new Rectangle(nextRight - button, pillRect.Y, button, PillH);
            timeRect = new Rectangle(nextRect.Left - timeW, pillRect.Y, timeW, PillH);
            seekRect = new Rectangle(seekX, pillRect.Y + (PillH - Dpi(4)) / 2,
                Math.Max(0, timeRect.Left - inset - seekX), Dpi(4));
            // 窗口缩放或首次读到时长都可能改变轨道，旧坐标不能再用于提交。
            if ((volDrag && oldSlider != volSliderRect) || (seeking && oldSeek != seekRect)) CancelGesture();
        }

        /// <summary>全屏布局：画面区铺满，底部一条深色底栏容纳返回、播放、进度、时间和音量。</summary>
        private void LayoutFullscreenChrome()
        {
            int barH = FullscreenBarH;
            int top = Math.Max(0, Height - barH);
            fullscreenBarRect = new Rectangle(0, top, Width, barH);
            videoCardRect = new Rectangle(0, 0, Math.Max(0, Width), top);

            int button = Math.Min(Dpi(44), Math.Max(Dpi(24), barH - Dpi(8)));
            int buttonY = top + (barH - button) / 2;
            backRect = new Rectangle(Dpi(8), buttonY, button, button);
            playRect = new Rectangle(backRect.Right + Dpi(2), buttonY, button, button);
            prevRect = nextRect = Rectangle.Empty;   // 全屏收起前后切换，键盘左右仍可用

            volRect = new Rectangle(Width - Dpi(8) - button, buttonY, button, button);
            int sliderW = Math.Min(Dpi(96), Math.Max(0, (Width - Dpi(280)) / 4));
            volSliderRect = sliderW >= Dpi(40)
                ? new Rectangle(volRect.Left - Dpi(8) - sliderW, top + (barH - Dpi(20)) / 2, sliderW, Dpi(20))
                : Rectangle.Empty;
            hintRect = Rectangle.Empty;   // 全屏没有顶栏，音量靠滑块与图标反馈

            int seekX = playRect.Right + Dpi(12);
            int minSeek = Dpi(96);
            int timeW = Math.Max(Dpi(duration >= 3600 ? 120 : 96),
                TextRenderer.MeasureText(FmtTime(duration) + " / " + FmtTime(duration),
                    Theme.CaptionFont, Size.Empty, TextFormatFlags.SingleLine).Width);
            int rightEdge = volSliderRect.IsEmpty ? volRect.Left : volSliderRect.Left;
            int room = rightEdge - Dpi(12) - seekX;
            // 窄竖屏：先收起时间列，再把音量滑块也让出去，保证进度条仍可拖动
            if (room - timeW - Dpi(12) < minSeek) timeW = 0;
            if (room - timeW - Dpi(12) < minSeek && !volSliderRect.IsEmpty)
            {
                volSliderRect = Rectangle.Empty;
                rightEdge = volRect.Left;
                room = rightEdge - Dpi(12) - seekX;
            }
            timeRect = new Rectangle(rightEdge - Dpi(12) - timeW, top, timeW, barH);
            seekRect = new Rectangle(seekX, top + (barH - Dpi(4)) / 2,
                Math.Max(0, timeRect.Left - Dpi(12) - seekX), Dpi(4));
            pillRect = fullscreenBarRect;   // 进度条命中沿用「操作条内」判定

            if ((volDrag && volSliderRect.IsEmpty) || (seeking && seekRect.IsEmpty)) CancelGesture();
        }

        /// <summary>音量滑块命中：纵向放宽便于按住拖动，横向不含两侧按钮。</summary>
        private bool HitVolumeSlider(Point p)
        {
            if (volSliderRect.Width <= 0) return false;
            Rectangle r = volSliderRect;
            r.Inflate(Dpi(4), Dpi(8));
            return r.Contains(p);
        }

        /// <summary>视频卡片：黑色圆角底 + 柔和投影；加载失败时在卡片内居中显示占位文案。</summary>
        private void DrawVideoCard(Graphics g)
        {
            if (videoCardRect.Width <= 0 || videoCardRect.Height <= 0) return;
            Draw.DrawShadow(g, videoCardRect, VideoRadius, 0.6f);
            using (SolidBrush b = new SolidBrush(VideoBg))
                Draw.FillRoundedRect(g, b, videoCardRect, VideoRadius);
            if (!loadFailed) return;
            DrawFailureText(g, videoCardRect);
        }

        /// <summary>失败占位：原因一行，下一行说明可以原地重试（内核可用时）。</summary>
        private void DrawFailureText(Graphics g, Rectangle area)
        {
            if (area.Width <= 0 || area.Height <= 0) return;
            // 失败占位：原因一行，下一行说明可以原地重试（内核可用时）
            Rectangle reason = new Rectangle(area.X, area.Y - Dpi(12), area.Width, area.Height);
            using (SolidBrush b = new SolidBrush(TextDim))
                Draw.DrawStringCenter(g, failText, Theme.BodyFont, b, reason);
            if (mpv == null) return;
            Rectangle retry = new Rectangle(area.X, area.Y + Dpi(18), area.Width, area.Height);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
                Draw.DrawStringCenter(g, "点播放或按空格重试", Theme.CaptionFont, b, retry);
        }

        private void DrawTopBar(Graphics g)
        {
            // 返回：与设置页、添加页同款的带框按钮
            Draw.DrawBackButton(g, backRect, hover == 3, press == 3, DpiHelper.ForControl(this));
            DrawVolumeHint(g, hintRect, Theme.TextSecondary);
        }

        /// <summary>音量提示：原悬浮条上方的提示条会被视频宿主窗口遮挡，改在顶栏右侧短暂显示。</summary>
        private void DrawVolumeHint(Graphics g, Rectangle area, Color color)
        {
            if (!muted && DateTime.UtcNow >= volUntil) return;
            string hint = muted ? "已静音" : "音量 " + volume + "%";
            TextRenderer.DrawText(g, hint, Theme.CaptionFont, area, color,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        /// <summary>底部信息栏：平铺底栏 + 顶部分隔线，左侧文件名、右侧当前/总数，与侧边栏底栏同风格。</summary>
        private void DrawInfoBar(Graphics g)
        {
            if (infoBarRect.Width <= 0 || infoBarRect.Height <= 0) return;
            using (Pen p = new Pen(Theme.Separator, 1))
                g.DrawLine(p, ChromePad, infoBarRect.Y, infoBarRect.Width - ChromePad, infoBarRect.Y);

            int pad = ChromePad;
            string count = (index + 1) + " / " + paths.Count;
            int countW = TextRenderer.MeasureText(count, Theme.CaptionFont).Width;
            Rectangle countR = new Rectangle(infoBarRect.Right - pad - countW, infoBarRect.Y,
                countW, infoBarRect.Height);
            Rectangle nameR = new Rectangle(infoBarRect.X + pad, infoBarRect.Y,
                Math.Max(0, countR.Left - CardGap - (infoBarRect.X + pad)), infoBarRect.Height);

            string name = paths.Count > 0 && index < paths.Count ? Path.GetFileName(paths[index]) : string.Empty;
            TextRenderer.DrawText(g, name, Theme.BodyFont, nameR, Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, count, Theme.CaptionFont, countR, Theme.TextSecondary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        private void DrawPill(Graphics g)
        {
            if (pillRect.IsEmpty) return;
            // 深色悬浮底：浅色背景上保持播放控件的对比度，投影拉开层次
            Draw.DrawShadow(g, pillRect, PillH / 2, 0.8f);
            using (SolidBrush b = new SolidBrush(Theme.TooltipBg))
                Draw.FillRoundedRect(g, b, pillRect, PillH / 2);

            bool single = paths.Count < 2;
            DrawPillBtn(g, prevRect, 0, single);
            DrawPlayPause(g);
            DrawSeek(g);
            DrawTime(g);
            DrawPillBtn(g, nextRect, 2, single);
            DrawVolumeSlider(g);
            DrawVolumeBtn(g);
        }

        /// <summary>全屏底栏：整条深色实底 + 返回箭头（白色）+ 播放控件；不画投影、圆角和文件信息。</summary>
        private void DrawFullscreenBar(Graphics g)
        {
            if (fullscreenBarRect.Width <= 0 || fullscreenBarRect.Height <= 0) return;
            using (SolidBrush b = new SolidBrush(Theme.TooltipBg))
                g.FillRectangle(b, fullscreenBarRect);
            if (hover == 3 || press == 3)
            {
                Color fill = press == 3 ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(34, 255, 255, 255);
                using (SolidBrush b = new SolidBrush(fill))
                    Draw.FillRoundedRect(g, b, backRect, Dpi(Theme.RadiusControl));
            }
            Draw.DrawIcon(g, UiIconKind.Back, backRect, TextWhite, DpiHelper.ForControl(this));
            DrawPlayPause(g);
            DrawSeek(g);
            DrawTime(g);
            DrawVolumeSlider(g);
            DrawVolumeBtn(g);
        }

        /// <summary>音量滑块：细轨道 + 当前音量填充 + 白色圆钮；静音时填充归零，拖动或滚轮后实时反映。</summary>
        private void DrawVolumeSlider(Graphics g)
        {
            Rectangle r = volSliderRect;
            if (r.Width <= 0 || r.Height <= 0) return;
            Color knob = loadFailed ? Color.FromArgb(110, 255, 255, 255) : TextWhite;
            int cy = r.Y + r.Height / 2;
            int h = Dpi(3);
            Rectangle track = new Rectangle(r.X, cy - h / 2, r.Width, h);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(90, 255, 255, 255)))
                Draw.FillRoundedRect(g, b, track, h / 2);
            int lvl = muted ? 0 : Math.Max(0, Math.Min(100, volume));
            int w = (int)Math.Round(r.Width * lvl / 100.0);
            if (w > 0)
            {
                Rectangle fill = new Rectangle(r.X, track.Y, w, h);
                using (SolidBrush b = new SolidBrush(knob))
                    Draw.FillRoundedRect(g, b, fill, h / 2);
            }
            int radius = Dpi(4);
            using (SolidBrush b = new SolidBrush(knob))
                g.FillEllipse(b, r.X + w - radius, cy - radius, radius * 2, radius * 2);
        }

        // 图标沿用 96 DPI 下的局部坐标，围绕按钮中心缩放，热区和悬停底色使用实际像素。
        private GraphicsState BeginIcon(Graphics g, Rectangle button)
        {
            GraphicsState state = g.Save();
            g.TranslateTransform(button.X + button.Width / 2F, button.Y + button.Height / 2F);
            float scale = DpiHelper.ForControl(this) / 96F;
            g.ScaleTransform(scale, scale);
            return state;
        }

        /// <summary>静音按钮：喇叭主体 + 声波（静音时画 ×），与操作条其他按钮同风格。</summary>
        private void DrawVolumeBtn(Graphics g)
        {
            DrawPillButtonBg(g, 4, volRect);
            GraphicsState state = BeginIcon(g, volRect);
            const float cx = -2, cy = 0;
            Color vol = loadFailed ? Color.FromArgb(110, 255, 255, 255) : TextWhite;
            using (GraphicsPath sp = new GraphicsPath())
            {
                sp.AddLine(cx - 8, cy - 2.5F, cx - 5, cy - 2.5F);
                sp.AddLine(cx - 5, cy - 2.5F, cx - 1, cy - 6);
                sp.AddLine(cx - 1, cy - 6, cx - 1, cy + 6);
                sp.AddLine(cx - 1, cy + 6, cx - 5, cy + 2.5F);
                sp.AddLine(cx - 5, cy + 2.5F, cx - 8, cy + 2.5F);
                sp.CloseFigure();
                using (SolidBrush b = new SolidBrush(vol)) g.FillPath(b, sp);
            }
            using (Pen pen = new Pen(vol, 1.5F))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (muted)
                {
                    g.DrawLine(pen, cx + 3, cy - 4, cx + 8, cy + 4);
                    g.DrawLine(pen, cx + 8, cy - 4, cx + 3, cy + 4);
                }
                else
                {
                    g.DrawArc(pen, cx + 1, cy - 3, 5, 6, -55, 110);
                    g.DrawArc(pen, cx + 1, cy - 5, 8, 10, -55, 110);
                }
            }
            g.Restore(state);
        }

        /// <summary>悬浮条图标按钮：‹ › 前后切换；single 时前后切换弱化。</summary>
        private void DrawPillBtn(Graphics g, Rectangle r, int id, bool dim)
        {
            DrawPillButtonBg(g, id, r);
            Color c = dim ? Color.FromArgb(90, 255, 255, 255) : TextWhite;
            GraphicsState state = BeginIcon(g, r);
            const float cx = 0, cy = 0;
            using (Pen pen = new Pen(c, 1.8F))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (id == 0)   // ‹
                {
                    g.DrawLine(pen, cx + 3, cy - 6, cx - 3, cy);
                    g.DrawLine(pen, cx - 3, cy, cx + 3, cy + 6);
                }
                else            // ›
                {
                    g.DrawLine(pen, cx - 3, cy - 6, cx + 3, cy);
                    g.DrawLine(pen, cx + 3, cy, cx - 3, cy + 6);
                }
            }
            g.Restore(state);
        }

        /// <summary>播放/暂停：播放中双竖线，其余三角（播放结束回到三角，可重播）。</summary>
        private void DrawPlayPause(Graphics g)
        {
            DrawPillButtonBg(g, 1, playRect);
            GraphicsState state = BeginIcon(g, playRect);
            const float cx = 0, cy = 0;
            // 失败态仍可点亮播放键（用于重试）；内核不可用时弱化为禁用色。
            Color icon = mpv == null ? Color.FromArgb(90, 255, 255, 255)
                : loadFailed ? Color.FromArgb(190, 255, 255, 255)
                : fileLoaded ? TextWhite : Color.FromArgb(90, 255, 255, 255);
            using (SolidBrush b = new SolidBrush(icon))
            {
                if (playing)
                {
                    g.FillRectangle(b, cx - 5F, cy - 6F, 3.5F, 12F);
                    g.FillRectangle(b, cx + 1.5F, cy - 6F, 3.5F, 12F);
                }
                else
                {
                    using (GraphicsPath tri = new GraphicsPath())
                    {
                        tri.AddLine(cx - 4F, cy - 6F, cx - 4F, cy + 6F);
                        tri.AddLine(cx - 4F, cy + 6F, cx + 6F, cy);
                        tri.CloseFigure();
                        g.FillPath(b, tri);
                    }
                }
            }
            g.Restore(state);
        }

        /// <summary>进度条：浅色轨道 + 强调色播放进度 + 白色圆钮（时长未知时只画轨道）。</summary>
        private void DrawSeek(Graphics g)
        {
            if (seekRect.Width <= 0) return;
            // 深色底上用两级蓝区分已播/未播，未填轨抬高不透明度保证可见性
            using (SolidBrush track = new SolidBrush(Color.FromArgb(90, 255, 255, 255)))
                Draw.FillRoundedRect(g, track, seekRect, Dpi(2));
            if (duration > 0)
            {
                int w = (int)Math.Round(seekRect.Width * (position / duration));
                Rectangle fill = new Rectangle(seekRect.X, seekRect.Y, Math.Max(0, Math.Min(w, seekRect.Width)), seekRect.Height);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(179, 222, 255)))
                    Draw.FillRoundedRect(g, b, fill, Dpi(2));
                float kx = fill.Right;
                float ky = seekRect.Y + seekRect.Height / 2F;
                int radius = Dpi(5);
                using (SolidBrush b = new SolidBrush(TextWhite))
                    g.FillEllipse(b, kx - radius, ky - radius, radius * 2, radius * 2);
                using (Pen edge = new Pen(Color.FromArgb(70, 0, 0, 0), 1F))
                    g.DrawEllipse(edge, kx - radius, ky - radius, radius * 2, radius * 2);
            }
        }

        /// <summary>时间列：加载中显示提示，失败留空，正常显示当前 / 总时长。</summary>
        private void DrawTime(Graphics g)
        {
            if (timeRect.Width <= 0) return;
            if (loadFailed) return;
            string text = !fileLoaded ? "加载中…" : FmtTime(position) + " / " + FmtTime(duration);
            TextRenderer.DrawText(g, text, Theme.CaptionFont, timeRect, TextWhite,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        private static string FmtTime(double sec)
        {
            if (sec < 0 || double.IsNaN(sec) || double.IsInfinity(sec)) sec = 0;
            int s = (int)Math.Floor(sec);
            int h = s / 3600;
            int m = (s % 3600) / 60;
            int ss = s % 60;
            return h > 0
                ? h + ":" + m.ToString("00") + ":" + ss.ToString("00")
                : m + ":" + ss.ToString("00");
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
                Draw.FillRoundedRect(g, b, r, Dpi(Theme.RadiusControl));
        }

        // ===== Win32 辅助 =====

        private const int GWL_STYLE = -16;
        private const int GW_CHILD = 5;
        private const int GW_HWNDNEXT = 2;
        private const int WS_DISABLED = 0x08000000;

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, int uCmd);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        /// <summary>
        /// mpv 渲染宿主：画面由 mpv 的 win32 VO 直接绘制，本控件不参与内容绘制；
        /// 禁用输入让鼠标消息穿透给父控件，保证播放器的单击/双击/滚轮逻辑统一。
        /// </summary>
        private sealed class VideoHost : Control
        {
            public VideoHost()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.Opaque
                    | ControlStyles.AllPaintingInWmPaint, true);
                SetStyle(ControlStyles.Selectable, false);
                BackColor = Color.Black;
                TabStop = false;
                Enabled = false;
            }

            /// <summary>mpv 要求宿主带 WS_CLIPCHILDREN，避免自绘与视频画面互相覆盖。</summary>
            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.Style |= 0x02000000;   // WS_CLIPCHILDREN
                    return cp;
                }
            }

            protected override void OnPaintBackground(PaintEventArgs e) { }
            protected override void OnPaint(PaintEventArgs e) { }
        }

        /// <summary>
        /// libmpv 最小封装：覆盖播放所需能力（加载文件、暂停、跳转、音量、时长/位置、加载/失败事件）。
        /// 属性与命令名均为 ASCII；文件路径等文本手工转 UTF-8，避免系统代码页对中文路径的破坏。
        /// </summary>
        private sealed class MpvEngine : IDisposable
        {
            private const string Dll = "libmpv-2.dll";
            private const int FormatFlag = 3;
            private const int FormatInt64 = 4;
            private const int FormatDouble = 5;
            private const int EventStartFile = 6;
            private const int EventEndFile = 7;
            private const int EventFileLoaded = 8;
            private const int EndFileReasonError = 4;

            private IntPtr ctx;
            private long requestedEntryId;
            private bool currentEntryStarted;

            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            private static extern IntPtr mpv_create();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
            private static extern int mpv_initialize(IntPtr ctx);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
            private static extern int mpv_set_option_string(IntPtr ctx, string name, string value);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
            private static extern int mpv_set_property_string(IntPtr ctx, string name, string value);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, EntryPoint = "mpv_get_property", CharSet = CharSet.Ansi)]
            private static extern int mpv_get_property_double(IntPtr ctx, string name, int format, ref double data);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, EntryPoint = "mpv_get_property", CharSet = CharSet.Ansi)]
            private static extern int mpv_get_property_flag(IntPtr ctx, string name, int format, ref int data);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, EntryPoint = "mpv_get_property", CharSet = CharSet.Ansi)]
            private static extern int mpv_get_property_int64(IntPtr ctx, string name, int format, ref long data);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
            private static extern IntPtr mpv_get_property_string(IntPtr ctx, string name);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            private static extern void mpv_free(IntPtr data);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            private static extern int mpv_command(IntPtr ctx, IntPtr args);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
            private static extern int mpv_request_log_messages(IntPtr ctx, string minLevel);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
            private static extern void mpv_terminate_destroy(IntPtr ctx);

            [StructLayout(LayoutKind.Sequential)]
            private struct MpvEvent
            {
                public int EventId;
                public int Error;
                public ulong ReplyUserdata;
                public IntPtr Data;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct MpvEventEndFile
            {
                public int Reason;
                public int Error;
                public long PlaylistEntryId;
                public long PlaylistInsertId;
                public int PlaylistInsertNumEntries;
            }

            /// <summary>视频输出：gpu 起不来时由 mpv 在同一实例内回退到 direct3d。
            /// 渲染后端在首次加载文件时才真正初始化，initialize 成功不代表画面可用，播放后另由 vo-configured 复核。</summary>
            internal const string VideoOutputs = "gpu,direct3d";

            /// <summary>创建并初始化内核；wid 为渲染宿主窗口句柄。失败时抛异常（DLL 缺失/选项或初始化失败）。</summary>
            public MpvEngine(IntPtr wid)
            {
                ctx = mpv_create();
                if (ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create 失败");
                try
                {
                    // 绑定渲染窗口（必须在 initialize 之前设置），并关闭所有自带交互/界面：
                    // 鼠标键盘输入全部由本控件接管，OSC/OSD 不显示
                    if (SetOption("wid", wid.ToInt64().ToString(CultureInfo.InvariantCulture)) < 0)
                        throw new InvalidOperationException("mpv 绑定渲染窗口失败");
                    if (SetOption("vo", VideoOutputs) < 0)
                        throw new InvalidOperationException("mpv 不支持视频输出 " + VideoOutputs);
                    SetOption("hwdec", "auto-safe");
                    SetOption("keep-open", "yes");
                    SetOption("idle", "yes");
                    SetOption("terminal", "no");
                    SetOption("config", "no");
                    SetOption("osc", "no");
                    SetOption("osd-level", "0");
                    SetOption("input-default-bindings", "no");
                    SetOption("input-vo-keyboard", "no");
                    SetOption("input-cursor", "no");
                    SetOption("input-media-keys", "no");
                    int r = mpv_initialize(ctx);
                    if (r < 0) throw new InvalidOperationException("mpv_initialize 失败(vo=" + VideoOutputs + "): " + r);
                    mpv_request_log_messages(ctx, "no");
                }
                catch
                {
                    mpv_terminate_destroy(ctx);
                    ctx = IntPtr.Zero;
                    throw;
                }
            }

            public void LoadFile(string path)
            {
                currentEntryStarted = false;
                // loadfile 默认替换整个列表。队列里可能还留有上一个文件的 START_FILE 和解码结果。
                if (Command("loadfile", path) < 0 ||
                    mpv_get_property_int64(ctx, "playlist/0/id", FormatInt64, ref requestedEntryId) < 0)
                    throw new InvalidOperationException("mpv 未能加载播放条目");
            }
            public bool SetPause(bool paused) { return SetString("pause", paused ? "yes" : "no"); }
            public void SetVolume(int volume)
            {
                SetString("volume", volume.ToString(CultureInfo.InvariantCulture));
            }
            public void SetMute(bool mute) { SetString("mute", mute ? "yes" : "no"); }
            public bool Seek(double seconds)
            {
                return Command("seek", seconds.ToString("0.###", CultureInfo.InvariantCulture), "absolute") >= 0;
            }
            public void Stop() { Command("stop"); }

            public bool TryGetDouble(string name, out double value)
            {
                value = 0;
                return ctx != IntPtr.Zero && mpv_get_property_double(ctx, name, FormatDouble, ref value) >= 0;
            }

            public bool TryGetFlag(string name, out bool value)
            {
                value = false;
                if (ctx == IntPtr.Zero) return false;
                int raw = 0;
                if (mpv_get_property_flag(ctx, name, FormatFlag, ref raw) < 0) return false;
                value = raw != 0;
                return true;
            }

            /// <summary>
            /// 当前文件有视频轨，但视频输出没有配置起来（显卡驱动/后端初始化失败时 mpv 会撤掉视频轨，只剩声音）。
            /// 视频轨按 track-list 判断，不看当前选中轨道：初始化失败的视频轨会被取消选中。
            /// </summary>
            public bool VideoOutputMissing()
            {
                if (ctx == IntPtr.Zero) return false;
                // 视频输出创建失败时 mpv 没有 VO 对象，vo-configured 属性不可用，同样按“没有画面”处理。
                bool configured;
                if (TryGetFlag("vo-configured", out configured) && configured) return false;
                long count = 0;
                if (mpv_get_property_int64(ctx, "track-list/count", FormatInt64, ref count) < 0) return false;
                for (int i = 0; i < count && i < 64; i++)
                {
                    string prefix = "track-list/" + i.ToString(CultureInfo.InvariantCulture) + "/";
                    bool albumArt;
                    if (GetString(prefix + "type") == "video" && !(TryGetFlag(prefix + "albumart", out albumArt) && albumArt)) return true;
                }
                return false;
            }

            private string GetString(string name)
            {
                IntPtr p = mpv_get_property_string(ctx, name);
                if (p == IntPtr.Zero) return null;
                try { return Marshal.PtrToStringAnsi(p); }
                finally { mpv_free(p); }
            }

            /// <summary>排空事件队列：识别文件加载完成与解码失败（END_FILE reason=ERROR）。</summary>
            public void DrainEvents(ref bool fileLoaded, ref bool error)
            {
                if (ctx == IntPtr.Zero) return;
                for (int i = 0; i < 128; i++)
                {
                    IntPtr evp = mpv_wait_event(ctx, 0);
                    if (evp == IntPtr.Zero) return;
                    MpvEvent ev = (MpvEvent)Marshal.PtrToStructure(evp, typeof(MpvEvent));
                    if (ev.EventId == 0) return;   // MPV_EVENT_NONE：队列已空
                    if (ev.EventId == EventStartFile)
                    {
                        // mpv_event_start_file 的首字段为 int64_t playlist_entry_id，FILE_LOADED 本身没有 ID。
                        currentEntryStarted = ev.Data != IntPtr.Zero && Marshal.ReadInt64(ev.Data) == requestedEntryId;
                        continue;
                    }
                    if (!currentEntryStarted) continue;
                    if (ev.EventId == EventFileLoaded) fileLoaded = true;
                    else if (ev.EventId == EventEndFile && ev.Data != IntPtr.Zero)
                    {
                        MpvEventEndFile ef = (MpvEventEndFile)Marshal.PtrToStructure(ev.Data, typeof(MpvEventEndFile));
                        if (ef.PlaylistEntryId == requestedEntryId && ef.Reason == EndFileReasonError) error = true;
                    }
                }
            }

            public void Dispose()
            {
                if (ctx == IntPtr.Zero) return;
                mpv_terminate_destroy(ctx);
                ctx = IntPtr.Zero;
            }

            private bool SetString(string name, string value)
            {
                return ctx != IntPtr.Zero && mpv_set_property_string(ctx, name, value) >= 0;
            }

            private int SetOption(string name, string value)
            {
                return mpv_set_option_string(ctx, name, value);
            }

            /// <summary>执行命令；参数按 UTF-8 编组（mpv 在 Windows 上要求 UTF-8 路径）。</summary>
            private int Command(params string[] args)
            {
                if (ctx == IntPtr.Zero) return -1;
                IntPtr[] ptrs = new IntPtr[args.Length + 1];
                try
                {
                    for (int i = 0; i < args.Length; i++) ptrs[i] = AllocUtf8(args[i]);
                    IntPtr argv = Marshal.AllocHGlobal(IntPtr.Size * ptrs.Length);
                    try
                    {
                        Marshal.Copy(ptrs, 0, argv, ptrs.Length);
                        return mpv_command(ctx, argv);
                    }
                    finally { Marshal.FreeHGlobal(argv); }
                }
                finally
                {
                    for (int i = 0; i < args.Length; i++)
                        if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
                }
            }

            private static IntPtr AllocUtf8(string text)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                IntPtr p = Marshal.AllocHGlobal(bytes.Length + 1);
                Marshal.Copy(bytes, 0, p, bytes.Length);
                Marshal.WriteByte(p, bytes.Length, 0);
                return p;
            }
        }
    }
}
