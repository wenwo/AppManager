using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace AppManager
{
    /// <summary>
    /// 自动扫描：监听开始菜单与桌面目录的新增 / 修改 / 改名 / 删除，
    /// 静默片刻后合并成一次通知，由主窗口触发静默重扫。
    /// 安装程序通常连续创建多个快捷方式，防抖可以避免扫描被打断多次。
    /// </summary>
    internal sealed class AutoScanWatcher : IDisposable
    {
        /// <summary>最后一条变更之后等待的静默时长。</summary>
        private const int DebounceMs = 1200;

        /// <summary>补偿未产生快捷方式事件的安装 / 更新和漏报。</summary>
        private const int PollMs = 15000;

        private readonly Control _ui;
        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private readonly Timer _debounce;
        private readonly Timer _poll;
        private readonly List<string> _newDesktopFiles = new List<string>();
        private readonly Dictionary<string, DateTime> _ignoredDeletions =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly object _ignoreLock = new object();
        // 监听启动时已存在的桌面快捷方式快照：用于区分「重命名已有项」（不搬运）与「新出现」（搬运）
        private readonly System.Collections.Generic.HashSet<string> _knownDesktopShortcuts =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _knownLock = new object();
        private bool _disposed;
        private bool _paused;
        private bool _dirtyWhilePaused;

        /// <summary>防抖后触发一次：表示「开始菜单或桌面发生了变化」。</summary>
        public event EventHandler ChangesDetected;

        public AutoScanWatcher(Control ui)
        {
            _ui = ui;

            _debounce = new Timer();
            _debounce.Interval = DebounceMs;
            _debounce.Tick += OnDebounceTick;

            _poll = new Timer();
            _poll.Interval = PollMs;
            _poll.Tick += OnPollTick;

            // 桌面只盯顶层：子目录（工程目录等）的增删不触发重扫，也不参与自动搬运
            Watch(DesktopOrganizer.UserDesktop, false);
            Watch(DesktopOrganizer.PublicDesktop, false);
            Watch(StartMenuPrograms(true), true);
            Watch(StartMenuPrograms(false), true);
            SnapshotDesktop(DesktopOrganizer.UserDesktop);
            SnapshotDesktop(DesktopOrganizer.PublicDesktop);
            _poll.Start();
        }

        private static string StartMenuPrograms(bool common)
        {
            string root = Environment.GetFolderPath(common
                ? Environment.SpecialFolder.CommonStartMenu
                : Environment.SpecialFolder.StartMenu);
            if (string.IsNullOrEmpty(root)) { return string.Empty; }
            return Path.Combine(root, "Programs");
        }

        private void Watch(string dir, bool includeSubdirectories)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { return; }
            try
            {
                FileSystemWatcher w = new FileSystemWatcher(dir);
                w.IncludeSubdirectories = includeSubdirectories;
                w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                    | NotifyFilters.LastWrite | NotifyFilters.Size;
                // 默认 4KB 缓冲在批量安装时容易溢出（丢事件），适当放大
                w.InternalBufferSize = 16 * 1024;
                w.Created += OnCreated;
                w.Changed += OnChanged;
                w.Renamed += OnRenamed;
                w.Deleted += OnDeleted;
                w.Error += OnWatcherError;
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex)
            {
                Paths.LogError(ex);
            }
        }

        /// <summary>取走桌面上新出现、待自动收纳的快捷方式（取完即清空）。</summary>
        public List<string> TakeNewDesktopFiles()
        {
            List<string> result = new List<string>(_newDesktopFiles);
            _newDesktopFiles.Clear();
            return result;
        }

        /// <summary>
        /// 程序自己把桌面快捷方式搬进收纳目录后，随之而来的「删除」事件不必再触发重扫。
        /// 需在搬运之前调用，否则事件可能先到。
        /// </summary>
        public void IgnoreDeletions(List<string> paths)
        {
            if (paths == null || paths.Count == 0) { return; }
            DateTime until = DateTime.UtcNow.AddSeconds(10);
            lock (_ignoreLock)
            {
                foreach (string path in paths)
                {
                    if (!string.IsNullOrEmpty(path)) { _ignoredDeletions[path] = until; }
                }
            }
        }

        private bool ConsumeIgnoredDeletion(string path)
        {
            if (string.IsNullOrEmpty(path)) { return false; }
            lock (_ignoreLock)
            {
                DateTime until;
                if (!_ignoredDeletions.TryGetValue(path, out until)) { return false; }
                _ignoredDeletions.Remove(path);
                return DateTime.UtcNow <= until;
            }
        }

        // ---------- 文件系统事件（线程池线程）→ 统一切回界面线程 ----------

        /// <summary>登记监听启动时桌面已有的顶层快捷方式，供重命名判定使用。</summary>
        private void SnapshotDesktop(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { return; }
            lock (_knownLock)
            {
                foreach (string f in files)
                    if (DesktopOrganizer.IsShortcutFile(f)) _knownDesktopShortcuts.Add(f);
            }
        }

        private void OnCreated(object sender, FileSystemEventArgs e)
        {
            bool desktop = IsDesktopWatcher(sender);
            if (desktop && !DesktopOrganizer.IsShortcutFile(e.FullPath)) return;   // 桌面临时下载文件等变化不触发全量重扫
            if (desktop && IsDesktopShortcut(e.FullPath))
                lock (_knownLock) { _knownDesktopShortcuts.Add(e.FullPath); }
            Post(e.FullPath, true);
        }

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            // 已有快捷方式被更新时只刷新目录，不作为新桌面入口自动搬运。
            Post(e.FullPath, false);
        }

        private void OnRenamed(object sender, RenamedEventArgs e)
        {
            bool desktop = IsDesktopWatcher(sender);
            bool oldShortcut = DesktopOrganizer.IsShortcutFile(e.OldFullPath);
            bool newShortcut = DesktopOrganizer.IsShortcutFile(e.FullPath);
            if (desktop && !oldShortcut && !newShortcut) return;
            bool wasKnown;
            lock (_knownLock)
            {
                wasKnown = oldShortcut && _knownDesktopShortcuts.Remove(e.OldFullPath);
                if (newShortcut && IsDesktopShortcut(e.FullPath)) _knownDesktopShortcuts.Add(e.FullPath);
            }
            // 重命名一个监听前已存在的桌面快捷方式 ≠ 新出现：不搬运，只触发重扫
            if (wasKnown) Post(string.Empty, false);
            else Post(newShortcut ? e.FullPath : string.Empty, newShortcut);
        }

        private void OnDeleted(object sender, FileSystemEventArgs e)
        {
            if (IsDesktopWatcher(sender) && !DesktopOrganizer.IsShortcutFile(e.FullPath)) return;
            lock (_knownLock) { _knownDesktopShortcuts.Remove(e.FullPath); }
            if (ConsumeIgnoredDeletion(e.FullPath)) { return; }
            Post(string.Empty, false);
        }

        private static bool IsDesktopWatcher(object sender)
        {
            FileSystemWatcher w = sender as FileSystemWatcher;
            if (w == null) return false;
            return SameDirectory(w.Path, DesktopOrganizer.UserDesktop)
                || SameDirectory(w.Path, DesktopOrganizer.PublicDesktop);
        }

        private static bool SameDirectory(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            return string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            // 缓冲区溢出会漏事件，直接安排一次重扫兜底
            Post(string.Empty, false);
        }

        private void Post(string path, bool maybeDesktopShortcut)
        {
            if (_disposed) { return; }
            try
            {
                // 窗口句柄没了（正在关闭）就不再排队，避免在非界面线程动 WinForms 计时器
                if (_ui == null || !_ui.IsHandleCreated) { return; }
                _ui.BeginInvoke((MethodInvoker)delegate { Enqueue(path, maybeDesktopShortcut); });
            }
            catch
            {
                // 窗口正在关闭：忽略即可
            }
        }

        private void Enqueue(string path, bool maybeDesktopShortcut)
        {
            if (_disposed) { return; }
            try
            {
                if (maybeDesktopShortcut && IsDesktopShortcut(path))
                {
                    if (!_newDesktopFiles.Contains(path)) { _newDesktopFiles.Add(path); }
                }
                if (_paused) { _dirtyWhilePaused = true; return; }
                _debounce.Stop();
                _debounce.Start();
            }
            catch
            {
                // 计时器已随窗口释放：忽略
            }
        }

        /// <summary>暂停重扫通知（桌面整理/还原期间调用，结束后 Resume 合并成一次）。</summary>
        public void Pause()
        {
            if (_disposed) return;
            // 暂停前已经排队的防抖事件也要在恢复后补发，避免整理期间的最后一次变化丢失。
            if (_debounce.Enabled) _dirtyWhilePaused = true;
            _paused = true;
            _debounce.Stop();
        }

        /// <summary>恢复通知；暂停期间有变化时补一次防抖重扫。</summary>
        public void Resume()
        {
            if (_disposed || !_paused) return;
            _paused = false;
            if (!_dirtyWhilePaused) return;
            _dirtyWhilePaused = false;
            _debounce.Start();
        }

        /// <summary>是否位于用户桌面 / 公共桌面下的快捷方式（本程序自身入口不算）。</summary>
        private static bool IsDesktopShortcut(string path)
        {
            if (string.IsNullOrEmpty(path)) { return false; }
            if (!DesktopOrganizer.IsShortcutFile(path)) { return false; }

            string[] roots = new string[] { DesktopOrganizer.UserDesktop, DesktopOrganizer.PublicDesktop };
            foreach (string root in roots)
            {
                if (!string.IsNullOrEmpty(root)
                    && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    return !DesktopOrganizer.IsSelfShortcut(path);
                }
            }
            return false;
        }

        private void OnDebounceTick(object sender, EventArgs e)
        {
            if (_disposed) { return; }
            _debounce.Stop();
            if (_paused) { _dirtyWhilePaused = true; return; }
            EventHandler handler = ChangesDetected;
            if (handler != null) { handler(this, EventArgs.Empty); }
        }

        private void OnPollTick(object sender, EventArgs e)
        {
            Enqueue(string.Empty, false);
        }

        public void Dispose()
        {
            if (_disposed) { return; }
            _disposed = true;

            _debounce.Stop();
            _poll.Stop();
            _debounce.Tick -= OnDebounceTick;
            _poll.Tick -= OnPollTick;
            _debounce.Dispose();
            _poll.Dispose();

            foreach (FileSystemWatcher w in _watchers)
            {
                try
                {
                    w.EnableRaisingEvents = false;
                    w.Dispose();
                }
                catch { }
            }
            _watchers.Clear();
            _newDesktopFiles.Clear();
            lock (_ignoreLock) { _ignoredDeletions.Clear(); }
        }
    }
}
