using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace AppManager
{
    internal struct DesktopOrganizeOptions
    {
        internal readonly bool Copy, Shortcuts, Files, Folders;

        internal DesktopOrganizeOptions(bool copy, bool shortcuts, bool files, bool folders)
        {
            Copy = copy;
            Shortcuts = shortcuts;
            Files = files;
            Folders = folders;
        }

        internal DesktopOrganizeOptions(AppConfig config)
            : this(config.OrganizeCopy, config.OrganizeShortcut, config.OrganizeFile, config.OrganizeDir) { }

        internal void ApplyTo(AppConfig config, bool automatic)
        {
            config.OrganizeCopy = Copy;
            config.OrganizeShortcut = Shortcuts;
            config.OrganizeFile = Files;
            config.OrganizeDir = Folders;
            config.AutoOrganizeDesktop = automatic;
        }

        internal string ModeText { get { return Copy ? "副本" : "搬家"; } }

        internal string ScopeText
        {
            get
            {
                List<string> names = new List<string>();
                if (Shortcuts) names.Add("快捷方式");
                if (Files) names.Add("文件");
                if (Folders) names.Add("文件夹");
                return string.Join("、", names.ToArray());
            }
        }

        internal string AutoDisabledReason(bool scan)
        {
            if (!scan) return "需要先在「扫描与收纳」开启自动扫描。";
            if (Copy) return "副本模式下不自动收纳。";
            if (!Shortcuts) return "需要在收纳范围中勾选「快捷方式」。";
            return null;
        }

        internal static bool AutoEnabled(AppConfig config)
        {
            return config.AutoOrganizeDesktop && new DesktopOrganizeOptions(config).AutoDisabledReason(config.AutoScan) == null;
        }
    }

    /// <summary>
    /// 桌面一键收纳/还原：只扫描桌面顶层，按「收纳范围」（快捷方式/文件/文件夹）
    /// 与「收纳模式」（搬家=移动 / 副本=拷贝）处理，并清理桌面、保留「应用中心」入口。
    /// 生成备份清单（config.DesktopBackup），支持单条还原与一键全部还原。
    /// </summary>
    internal class DesktopOrganizer
    {
        private readonly AppConfig config;
        private static string BackupDir { get { return Paths.DesktopBackupDir; } }
        private static string QuickCenterDirPath { get { return Path.Combine(Paths.DataDir, "QuickCenter"); } }

        private const string FilesSub = "Files";
        private const string FoldersSub = "Folders";

        // 自动收纳、手动整理、还原共用一把锁，避免后台监听与“还原全部”同时改写同一份清单。
        private static readonly object OperationLock = new object();
        private static readonly Dictionary<string, DateTime> AutoStashIgnore =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static int restoreDepth;   // 进行中的还原层数（RestoreAll 内嵌 RestoreOne），只在持有 OperationLock 时读写

        public DesktopOrganizer(AppConfig cfg) { config = cfg; }

        /// <summary>最近一次 RestoreOne 的失败原因，供界面显示，避免统一误报“备份已不存在”。</summary>
        public string LastRestoreError { get; private set; }

        internal int FailedItems { get; private set; }
        internal int IncompleteMoves { get; private set; }
        internal string OrganizeWarning
        {
            get
            {
                return (FailedItems > 0 ? FailedItems + " 项未完成，请检查占用或权限后重试。" : "")
                    + (IncompleteMoves > 0 ? IncompleteMoves + " 项在桌面有残留，请核对收纳清单。" : "");
            }
        }

        /// <summary>备份目录路径（供外部判断/重扫使用）。</summary>
        public static string BackupPath { get { return BackupDir; } }

        /// <summary>布局备份等需要与桌面搬动串行化的操作共用此入口。</summary>
        internal static void RunExclusive(Action operation)
        {
            lock (OperationLock) operation();
        }

        internal static T RunExclusive<T>(Func<T> operation)
        {
            lock (OperationLock) return operation();
        }

        internal static object OperationSync { get { return OperationLock; } }

        /// <summary>
        /// 是否有整理/还原/自动收纳/布局恢复正在搬动文件（另一线程持有操作锁）。
        /// 退出前检查：搬到一半被结束会留下已移动但未登记的文件。
        /// </summary>
        internal static bool IsOperationRunning
        {
            get
            {
                if (!System.Threading.Monitor.TryEnter(OperationLock)) return true;
                System.Threading.Monitor.Exit(OperationLock);
                return false;
            }
        }

        /// <summary>快捷中心收纳主目录：文件夹收进此目录，文件收进其 Files 子目录。</summary>
        public static string QuickCenterDir { get { return QuickCenterDirPath; } }

        /// <summary>自测注入的用户桌面 / 公共桌面目录；非空时替代系统桌面，避免用例在真实桌面上建文件。</summary>
        internal static string UserDesktopOverride = null;
        internal static string PublicDesktopOverride = null;

        /// <summary>当前用户桌面目录（自动监听用）。</summary>
        public static string UserDesktop
        {
            get { return UserDesktopOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
        }

        /// <summary>公共桌面目录（所有用户共享）。</summary>
        public static string PublicDesktop
        {
            get { return PublicDesktopOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory); }
        }

        /// <summary>按真实启动目标判断是否为本程序自身的快捷方式，与显示名称无关。</summary>
        public static bool IsSelfShortcut(string shortcutPath)
        {
            if (string.IsNullOrEmpty(shortcutPath)
                || !string.Equals(Path.GetExtension(shortcutPath), ".lnk", StringComparison.OrdinalIgnoreCase)) return false;
            AppInfo app = Scanner.ResolveShortcut(shortcutPath, "Desktop");
            return app != null && Scanner.IsSelfTarget(app.TargetPath);
        }

        /// <summary>
        /// 自动收纳一批桌面快捷方式到收纳目录根并登记还原清单（自动监听触发时使用）。
        /// 已消失、非快捷方式、本程序自身的入口、指向文件夹或文档的快捷方式都会被跳过，返回成功收纳数。
        /// </summary>
        public static int AutoStashShortcuts(AppConfig cfg, List<string> paths, out int failed)
        {
            failed = 0;
            if (cfg == null || paths == null || cfg.LoadFailed) return 0;
            lock (OperationLock)
            {
                int moved = 0;
                foreach (string path in paths)
                {
                    if (string.IsNullOrEmpty(path) || !File.Exists(path) || IsAutoStashSuppressed(path)) continue;
                    if (!IsShortcutFile(path) || !IsSoftwareShortcut(path)) continue;
                    string dest = null;   // 仅在复制或替换成功后登记，不能回滚未经本次操作的目标。
                    bool sourceRemoved = false;
                    string previousFile = null;
                    DesktopBackupEntry entry = null;
                    bool oldCopy = false;
                    try
                    {
                        if (!Directory.Exists(ShortcutDestDir)) Directory.CreateDirectory(ShortcutDestDir);
                        string candidate = Path.Combine(ShortcutDestDir, Path.GetFileName(path));
                        bool reserved = false;
                        // _1 等后缀是备份名，实际桌面也可能有这个名字。只复用相同来源和启动目标。
                        foreach (DesktopBackupEntry existing in cfg.DesktopBackup)
                        {
                            if (existing == null) continue;
                            if (string.Equals(existing.CurrentPath, candidate, StringComparison.OrdinalIgnoreCase))
                            {
                                reserved = true;
                                if (File.Exists(candidate) && !string.IsNullOrEmpty(existing.OriginalPath)
                                    && existing.OriginalPath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                                    throw new IOException("同名收纳记录的原路径无效，请先核对清单。");
                            }
                            if (!existing.IsShortcut || existing.IsDir || !string.Equals(existing.OriginalPath, path, StringComparison.OrdinalIgnoreCase)
                                || !IsManagedBackupPath(existing.CurrentPath) || !IsShortcutFile(existing.CurrentPath)
                                || !string.Equals(Path.GetDirectoryName(existing.CurrentPath), ShortcutDestDir, StringComparison.OrdinalIgnoreCase)
                                || !File.Exists(existing.CurrentPath)
                                || !SameShortcutLaunch(existing.CurrentPath, path)) continue;
                            entry = existing;
                            oldCopy = entry.IsCopy;
                            break;
                        }
                        if (entry != null) candidate = entry.CurrentPath;
                        else if (reserved || File.Exists(candidate) || Directory.Exists(candidate))
                            candidate = UniquePath(ShortcutDestDir, Path.GetFileName(path), false, cfg.DesktopBackup);
                        previousFile = InstallShortcut(path, candidate, entry != null);
                        dest = candidate;
                        try { File.Delete(path); sourceRemoved = true; }
                        catch (Exception ex) { Paths.LogError(new IOException("自动收纳已复制但源快捷方式未删除: " + path, ex)); }

                        if (entry == null)
                        {
                            entry = new DesktopBackupEntry { OriginalPath = path, CurrentPath = dest, IsShortcut = true };
                            cfg.DesktopBackup.Add(entry);
                        }
                        entry.IsCopy = !sourceRemoved;
                        if (!cfg.Save("physical.desktop.autostash")) throw new IOException("自动收纳清单保存失败：" + cfg.DatabaseError);
                        if (previousFile != null) CleanupShortcutTemp(previousFile);
                        moved++;
                    }
                    catch (Exception ex)
                    {
                        Paths.LogError(ex);
                        failed++;
                        if (dest == null) continue;
                        if (previousFile == null) cfg.DesktopBackup.Remove(entry);
                        else entry.IsCopy = oldCopy;
                        RestoreAutoStashSource(path, dest, sourceRemoved, previousFile);
                    }
                }
                return moved;
            }
        }

        private static bool SameShortcutLaunch(string left, string right)
        {
            AppInfo first = Scanner.ResolveShortcut(left, "Desktop");
            AppInfo second = Scanner.ResolveShortcut(right, "Desktop");
            return first != null && second != null && Scanner.SameLaunchIdentity(first, second);
        }

        private static string InstallShortcut(string source, string dest, bool replace)
        {
            string temp = Path.Combine(Path.GetDirectoryName(dest), "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(source, temp, false);
                if (!SameFileContent(source, temp)) throw new IOException("自动收纳快捷方式校验失败。");
                // 仅调整收纳副本。只读目标会阻止后续替换和失败时回滚旧版。
                FileAttributes attributes = File.GetAttributes(temp);
                if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(temp, attributes & ~FileAttributes.ReadOnly);
                if (!replace) { File.Move(temp, dest); return null; }
                string previous = temp + ".old.tmp";
                File.Replace(temp, dest, previous, true);
                return previous;
            }
            finally { CleanupShortcutTemp(temp); }
        }

        private static void CleanupShortcutTemp(string path)
        {
            try { if (File.Exists(path)) DeleteBackupCopy(path); }
            catch (Exception ex) { Paths.LogError(new IOException("自动收纳临时文件未能清理：" + path, ex)); }
        }

        private static void RestoreAutoStashSource(string source, string dest, bool sourceRemoved, string previous)
        {
            try
            {
                if (sourceRemoved)
                {
                    SuppressAutoStash(source);
                    File.Copy(dest, source, false);
                }
                if (!SameFileContent(source, dest)) throw new IOException("桌面文件已变化，保留收纳副本。");
                if (previous == null) DeleteBackupCopy(dest);
                else File.Replace(previous, dest, null, true);
            }
            catch (Exception ex) { Paths.LogError(new IOException("自动收纳失败后恢复源快捷方式失败: " + source, ex)); }
        }

        /// <summary>还原后抑制自动收纳的时长，从整个还原操作结束时起算。</summary>
        internal static readonly TimeSpan AutoStashQuiet = TimeSpan.FromSeconds(30);

        /// <summary>
        /// 还原后短暂抑制自动收纳，避免刚回到桌面的快捷方式又被监听器收走。
        /// 还原操作进行中先登记为“挂起”（不过期），整个操作结束时再统一开始计时：
        /// “还原全部”耗时超过抑制时长时，早先还原的项不会在补扫时已经过期。
        /// </summary>
        private static void SuppressAutoStash(params string[] paths)
        {
            lock (AutoStashIgnore)
            {
                DateTime until = restoreDepth > 0 ? DateTime.MaxValue : DateTime.UtcNow + AutoStashQuiet;
                foreach (string path in paths)
                    if (!string.IsNullOrEmpty(path)) AutoStashIgnore[path] = until;
            }
        }

        /// <summary>结束一层还原操作（持有 OperationLock 时调用）；最外层结束时挂起的抑制项开始计时。</summary>
        private static void EndRestore()
        {
            if (--restoreDepth > 0) return;
            lock (AutoStashIgnore)
            {
                DateTime until = DateTime.UtcNow + AutoStashQuiet;
                foreach (string path in new List<string>(AutoStashIgnore.Keys))
                    if (AutoStashIgnore[path] == DateTime.MaxValue) AutoStashIgnore[path] = until;
            }
        }

        private static bool IsAutoStashSuppressed(string path)
        {
            lock (AutoStashIgnore)
            {
                DateTime until;
                if (!AutoStashIgnore.TryGetValue(path, out until)) return false;
                if (DateTime.UtcNow <= until) return true;
                AutoStashIgnore.Remove(path);
                return false;
            }
        }

        /// <summary>保存失败时撤回本次收纳：搬家移回原位，副本删除本次新建的目标。</summary>
        private static void RollbackBackedItem(string source, string dest, bool isDir, bool sourceRemoved, List<string> copied)
        {
            try
            {
                bool exists = isDir ? Directory.Exists(dest) : File.Exists(dest);
                if (!exists) return;
                if (sourceRemoved)
                {
                    if (isDir) MoveDirectory(dest, source);
                    else MoveFile(dest, source);
                }
                else if (isDir)
                {
                    // 仅清理复制快照中的目标，保留后来新增的内容，不改动只读源文件。
                    string root = NormalizeRoot(Path.GetFullPath(source));
                    for (int i = copied.Count - 1; i >= 0; i--)
                    {
                        string path = Path.Combine(dest, copied[i].Substring(root.Length).TrimStart('\\', '/'));
                        SafeDirectory.EnsureNoLinks(path);
                        if (Directory.Exists(path)) Directory.Delete(path, false);
                        else if (File.Exists(path)) DeleteBackupCopy(path);
                    }
                }
                else DeleteBackupCopy(dest);
            }
            catch (Exception ex) { Paths.LogError(new IOException("收纳保存失败后撤回失败: " + dest, ex)); }
        }

        private static void DeleteBackupCopy(string path)
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
        // 各类目标的备份落点：快捷方式沿用历史扁平布局，文件/文件夹各归子目录
        private static string ShortcutDestDir { get { return BackupDir; } }
        private static string FileDestDir { get { return Path.Combine(BackupDir, FilesSub); } }
        private static string FolderDestDir { get { return Path.Combine(BackupDir, FoldersSub); } }

        /// <summary>
        /// 一键整理桌面：收纳桌面条目，并确保桌面保留「应用中心」入口。
        /// GUI「整理桌面」与命令行 --tidy-desktop 共用此逻辑，返回收纳条目数。
        /// </summary>
        public int TidyDesktop(string exePath)
        {
            return TidyDesktop(exePath, new DesktopOrganizeOptions(config));
        }

        internal int TidyDesktop(string exePath, DesktopOrganizeOptions options)
        {
            lock (OperationLock)
            {
                int count = Organize(options);
                try { EnsureLauncherShortcutOnDesktop(exePath); }
                catch (Exception ex) { FailedItems++; Paths.LogError(new IOException("创建应用中心快捷方式失败。", ex)); }
                return count;
            }
        }

        /// <summary>复用自己的入口；同名项属于其他程序或无法识别时，另取新名，绝不覆盖。</summary>
        public static void EnsureLauncherShortcutOnDesktop(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return;
            string desk = UserDesktop;
            if (string.IsNullOrEmpty(desk)) return;
            string lnk = Path.Combine(desk, "应用中心.lnk");
            if (File.Exists(lnk) && IsSelfShortcut(lnk)) return;
            foreach (string other in Directory.EnumerateFiles(desk, "应用中心_*.lnk"))
                if (IsSelfShortcut(other)) return;
            if (File.Exists(lnk) || Directory.Exists(lnk)) lnk = UniquePath(desk, "应用中心.lnk", false);
            CreateShortcut(lnk, exePath, "应用中心");
        }

        /// <summary>先写入并校验临时快捷方式，最后以不覆盖方式发布。</summary>
        private static void CreateShortcut(string lnkPath, string target, string desc)
        {
            string temp = Path.Combine(Path.GetDirectoryName(lnkPath), "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Scanner.SaveShortcut(temp, target, desc);
                AppInfo saved = Scanner.ResolveShortcut(temp, "Desktop");
                if (saved == null || !string.Equals(saved.TargetPath, target, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("应用中心快捷方式校验失败。");
                File.Move(temp, lnkPath);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception ex) { Paths.LogError(ex); }
            }
        }

        /// <summary>收纳桌面条目（按配置的范围与模式）；返回收纳条目数。配置读取失败时拒绝执行。</summary>
        internal int Organize(DesktopOrganizeOptions options)
        {
            lock (OperationLock)
            {
                FailedItems = IncompleteMoves = 0;
                if (config.LoadFailed) throw new IOException("配置读取失败，已停止整理桌面：" + config.DatabaseError);
                List<string> desktops = new List<string>
                {
                    UserDesktop,
                    PublicDesktop
                };
                if (!Directory.Exists(BackupDir)) Directory.CreateDirectory(BackupDir);
                // 合并而非清空：保留历史收纳记录（二次收纳不丢上一批的还原信息），
                // 只剔除备份文件已被手动删除/还原的旧记录。
                int removed = config.DesktopBackup.RemoveAll(delegate(DesktopBackupEntry e)
                {
                    if (e == null || string.IsNullOrEmpty(e.CurrentPath)) return true;
                    return e.IsDir ? !Directory.Exists(e.CurrentPath) : !File.Exists(e.CurrentPath);
                });
                if (removed > 0 && !config.Save("physical.desktop.organize")) throw new IOException("整理清单未能保存：" + config.DatabaseError);
                int count = 0;
                foreach (string desk in desktops)
                {
                    if (!Directory.Exists(desk)) continue;
                    count += ScanAndMove(desk, options);
                }
                return count;
            }
        }
        private int ScanAndMove(string dir, DesktopOrganizeOptions options)
        {
            int count = 0;

            if (options.Shortcuts || options.Files)
            {
                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch (Exception ex) { FailedItems++; Paths.LogError(ex); files = new string[0]; }
                foreach (string f in files)
                {
                    bool shortcut = IsShortcutFile(f);
                    if (shortcut ? !options.Shortcuts : !options.Files) continue;
                    string name = Path.GetFileName(f);
                    if (IsSkippable(name, f)) continue;
                    count += BackupItem(f, shortcut ? ShortcutDestDir : FileDestDir, name, false, shortcut, options.Copy);
                }
            }

            if (!options.Folders) return count;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (Exception ex) { FailedItems++; Paths.LogError(ex); return count; }
            foreach (string s in subs)
            {
                string name = Path.GetFileName(s);
                if (IsSkippable(name, s)) continue;
                count += BackupItem(s, FolderDestDir, name, true, false, options.Copy);
            }
            return count;
        }

        /// <summary>
        /// 备份单个桌面条目：搬家=移动（默认），副本=拷贝（保留原件）。
        /// 同名目标另存新名字；跨卷目录先登记完整搬家目标，再尝试清理源目录。
        /// </summary>
        private int BackupItem(string source, string destDir, string name, bool isDir, bool isShortcut, bool copy)
        {
            string dest = null;
            bool sourceRemoved = false;
            try
            {
                if (!Directory.Exists(destDir)) Directory.CreateDirectory(destDir);
                dest = Path.Combine(destDir, name);
                if (Directory.Exists(dest) || File.Exists(dest)) dest = UniquePath(destDir, name, isDir);

                List<string> copied = null;
                if (isDir)
                {
                    if (copy || !SameVolumeAs(source, dest)) copied = CopyDir(source, dest);
                    else { Directory.Move(source, dest); sourceRemoved = true; }
                }
                else if (copy) File.Copy(source, dest, false);
                else sourceRemoved = MoveFile(source, dest);

                Record(source, dest, isDir, isShortcut, copy || (!isDir && !sourceRemoved));
                if (!config.Save("physical.desktop.organize"))
                {
                    DesktopBackupEntry added = config.DesktopBackup.Count == 0 ? null : config.DesktopBackup[config.DesktopBackup.Count - 1];
                    if (added != null && string.Equals(added.CurrentPath, dest, StringComparison.OrdinalIgnoreCase))
                        config.DesktopBackup.Remove(added);
                    RollbackBackedItem(source, dest, isDir, sourceRemoved, copied);
                    throw new IOException("收纳清单未能保存：" + config.DatabaseError);
                }
                // 保存失败时源目录尚未改动。部分删源时保留完整搬家记录，还原会避开残留目录。
                if (!copy && copied != null)
                {
                    DeleteCopiedSource(NormalizeRoot(Path.GetFullPath(source)), Path.GetFullPath(dest), copied);
                    sourceRemoved = !Directory.Exists(source);
                }
                if (!copy && !sourceRemoved) IncompleteMoves++;
                return 1;
            }
            catch (Exception ex)
            {
                FailedItems++;
                Debug.WriteLine("收纳失败 " + source + ": " + ex.Message);
                Paths.LogError(ex);
                return 0;
            }
        }
        private void Record(string original, string current, bool isDir, bool isShortcut, bool isCopy)
        {
            // 同一当前路径只保留最新记录，避免合并模式下重复登记
            for (int i = config.DesktopBackup.Count - 1; i >= 0; i--)
            {
                DesktopBackupEntry ex = config.DesktopBackup[i];
                if (ex != null && string.Equals(ex.CurrentPath, current, StringComparison.OrdinalIgnoreCase))
                    config.DesktopBackup.RemoveAt(i);
            }
            DesktopBackupEntry e = new DesktopBackupEntry();
            e.OriginalPath = original;
            e.CurrentPath = current;
            e.IsDir = isDir;
            e.IsShortcut = isShortcut;
            e.IsCopy = isCopy;
            config.DesktopBackup.Add(e);
        }

        public static bool IsShortcutFile(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".lnk" || ext == ".url";
        }

        /// <summary>
        /// 只收纳软件快捷方式：指向文件夹或文档的 .lnk 留在桌面原地——快捷中心只展示软件，收走后就找不到了。
        /// 无法解析的 .lnk 与 .url 沿用原规则照常收纳。internal 供回归测试。
        /// </summary>
        internal static bool IsSoftwareShortcut(string path)
        {
            if (!string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase)) return true;
            AppInfo app = Scanner.ResolveShortcut(path, "Desktop");
            return app == null || (!Scanner.IsSelfTarget(app.TargetPath) && Scanner.IsSoftwareTarget(app));
        }

        /// <summary>是否跳过：本程序入口、desktop.ini/缩略图缓存、隐藏或系统属性项。</summary>
        private static bool IsSkippable(string name, string fullPath)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string lower = name.ToLowerInvariant();
            if (lower == "desktop.ini" || lower == "thumbs.db") return true;
            try
            {
                FileAttributes at = File.GetAttributes(fullPath);
                if ((at & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) return true;
                return (at & FileAttributes.Directory) == 0 && IsShortcutFile(fullPath) && !IsSoftwareShortcut(fullPath);
            }
            catch (Exception ex) { Paths.LogError(ex); return true; }
        }

        /// <summary>在目标目录取不冲突的唯一路径（重名追加 _1/_2…）。</summary>
        private static string UniquePath(string dir, string name, bool isDir, List<DesktopBackupEntry> reserved = null)
        {
            string baseName = isDir ? name : Path.GetFileNameWithoutExtension(name);
            string ext = isDir ? string.Empty : Path.GetExtension(name);
            int i = 1;
            string cand;
            do { cand = Path.Combine(dir, baseName + "_" + i + ext); i++; }
            while (File.Exists(cand) || Directory.Exists(cand) || (reserved != null && reserved.Exists(delegate(DesktopBackupEntry e)
                { return e != null && string.Equals(e.CurrentPath, cand, StringComparison.OrdinalIgnoreCase); })));
            return cand;
        }

        /// <summary>递归拷贝目录（副本模式用）。</summary>
        private static List<string> CopyDir(string src, string dst)
        {
            if (Directory.Exists(dst) || File.Exists(dst)) throw new IOException("复制目标已存在。");
            string staging = dst + ".copy-" + Guid.NewGuid().ToString("N");
            try
            {
                List<string> copied = SafeDirectory.Copy(src, staging, false, new SafeDirectory.Budget());
                Directory.Move(staging, dst);
                return copied;
            }
            finally { TryDeleteDir(staging); }
        }

        private static bool IsReparsePoint(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch { return true; }
        }

        /// <summary>
        /// 规范化用户配置的存储根目录：盘符根（H:\）去掉末尾分隔符后只剩「H:」，
        /// 会被系统当成「H 盘的当前目录」，使 H:\Files 退化为 H:Files 这种盘相对路径。
        /// 故对盘符根补回分隔符；普通路径仅去除末尾多余分隔符；空值原样返回。
        /// </summary>
        internal static string NormalizeRoot(string root)
        {
            if (string.IsNullOrEmpty(root)) return root;
            string r = root.Trim().TrimEnd('\\', '/');
            if (r.Length == 2 && r[1] == ':') r = r + "\\";
            return r;
        }

        /// <summary>
        /// 搬迁目录到目标路径：同卷直接 Move（快且原子）；跨卷时 .NET Framework 的 Directory.Move
        /// 会抛「源路径和目标路径必须具有相同的根」，改为「递归复制 + 删除源」实现。复制中断时
        /// 清理残留目标并抛出，源目录保持原样，避免数据丢失。
        /// </summary>
        /// <returns>
        /// 源目录是否已完全移除。跨卷时复制期间新增/修改的文件、被占用的文件会保留在源位置（不丢数据），
        /// 此时返回 false，目标已是完整副本。同卷移动恒为 true。
        /// </returns>
        internal static bool MoveDirectory(string source, string dest)
        {
            if (SameVolumeAs(source, dest))
            {
                Directory.Move(source, dest);
                return true;
            }
            List<string> copied = CopyDir(source, dest); // 完整复制后才安装目标；失败只清理本次临时目录。
            DeleteCopiedSource(NormalizeRoot(Path.GetFullPath(source)), Path.GetFullPath(dest), copied);
            return !Directory.Exists(source);
        }

        /// <summary>
        /// 跨卷移动的删源阶段：只删除复制快照里、且与目标副本大小和修改时间一致的文件；
        /// 目录自深向浅非递归删除，保留下来的文件或复制期间新出现的内容使目录非空而保留。
        /// </summary>
        private static void DeleteCopiedSource(string source, string dest, List<string> copied)
        {
            for (int i = copied.Count - 1; i >= 0; i--)
            {
                string path = copied[i];
                string copy = Path.Combine(dest, path.Substring(source.Length).TrimStart('\\', '/'));
                if (Directory.Exists(path))
                {
                    try { Directory.Delete(path, false); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    continue;
                }
                try
                {
                    FileInfo original = new FileInfo(path), target = new FileInfo(copy);
                    if (!original.Exists) continue;
                    if (!target.Exists || original.Length != target.Length || original.LastWriteTimeUtc != target.LastWriteTimeUtc)
                        continue;   // 复制后被修改：保留源文件，由用户决定取舍
                    if ((original.Attributes & FileAttributes.ReadOnly) != 0)
                        original.Attributes &= ~FileAttributes.ReadOnly;
                    original.Delete();
                }
                catch (Exception ex)
                {
                    Paths.LogError(new IOException("跨卷移动已复制但源文件未删除: " + path, ex));
                }
            }
        }

        /// <summary>
        /// 移动文件：同卷直接 Move；跨卷先复制到目标目录内的临时名再改名到位（不覆盖他人文件），
        /// 最后删除源文件。返回 false 表示副本已就位但源文件未能删除（被占用/无权限）。
        /// </summary>
        internal static bool MoveFile(string source, string dest)
        {
            if (SameVolumeAs(source, dest))
            {
                File.Move(source, dest);
                return true;
            }
            string staging = dest + ".copy-" + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(source, staging, false);
                File.Move(staging, dest);   // 目标若在此期间出现则失败，不覆盖
            }
            finally
            {
                try { if (File.Exists(staging)) File.Delete(staging); } catch { }
            }
            try
            {
                FileInfo original = new FileInfo(source);
                if ((original.Attributes & FileAttributes.ReadOnly) != 0)
                    original.Attributes &= ~FileAttributes.ReadOnly;
                original.Delete();
                return true;
            }
            catch (Exception ex)
            {
                Paths.LogError(new IOException("跨卷移动已复制但源文件删除失败: " + source, ex));
                return false;
            }
        }

        /// <summary>源与目标（尚不存在，按其所在目录判断）是否同一卷；挂载点按实际卷区分，无法确认时按跨卷处理。</summary>
        private static bool SameVolumeAs(string source, string dest)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(dest).TrimEnd('\\', '/'));
            return !string.IsNullOrEmpty(parent) && FileImport.SameVolume(Path.GetFullPath(source), parent);
        }

        /// <summary>尽力删除目录，失败静默（用于清理搬迁残留）。</summary>
        private static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch { }
        }

        /// <summary>一键还原全部收纳项；返回成功还原条目数（失败项保留在清单中）。</summary>
        public int RestoreAll()
        {
            lock (OperationLock)
            {
                int count = 0;
                restoreDepth++;   // 整批结束后才开始计抑制时间，早还原的项不会在批量还原途中过期
                try
                {
                    List<DesktopBackupEntry> snapshot = new List<DesktopBackupEntry>(config.DesktopBackup);
                    foreach (DesktopBackupEntry e in snapshot)
                    {
                        if (e == null || string.IsNullOrEmpty(e.OriginalPath)) continue;   // 补登项仅允许逐项确认后送到个人桌面
                        if (!RestoreOne(e)) continue;   // 失败项保留，避免丢失还原线索
                        count++;
                        config.DesktopBackup.Remove(e);
                        if (!config.Save("physical.desktop.restore"))
                        {
                            // Save 失败会从数据库重载配置；仅在重载也失败、记录确实缺失时补回线索。
                            bool present = config.DesktopBackup.Exists(delegate(DesktopBackupEntry value)
                            { return value != null && string.Equals(value.CurrentPath, e.CurrentPath, StringComparison.OrdinalIgnoreCase); });
                            if (!present) config.DesktopBackup.Add(e);
                            break;
                        }
                    }
                }
                finally { EndRestore(); }
                return count;
            }
        }

        internal bool RestoreUnknownToPersonalDesktop(DesktopBackupEntry entry)
        {
            string desk = UserDesktop;
            if (!string.IsNullOrEmpty(entry.OriginalPath) || string.IsNullOrEmpty(desk) || !IsManagedBackupPath(entry.CurrentPath))
            {
                LastRestoreError = "请检查个人桌面和收纳文件的位置。";
                return false;
            }
            // 不回填猜测的路径。还原失败时仍需用户重新确认，且不能把唯一备份当成副本清理。
            return RestoreOne(new DesktopBackupEntry { CurrentPath = entry.CurrentPath, IsDir = entry.IsDir,
                OriginalPath = Path.Combine(desk, Path.GetFileName(entry.CurrentPath)), IsShortcut = entry.IsShortcut });
        }

        /// <summary>
        /// 还原单条：副本模式先核对原件，原件仍在且内容一致才清理备份副本（进回收站）；
        /// 原件已丢失则按搬家逻辑移回。搬家模式把备份项移回原位置。
        /// 返回是否已处理（备份缺失或移动不完整时保留清单项）。
        /// </summary>
        public bool RestoreOne(DesktopBackupEntry e)
        {
            LastRestoreError = null;
            if (e == null) { LastRestoreError = "还原记录为空。"; return false; }
            lock (OperationLock)
            {
                restoreDepth++;
                try
                {
                    if (!IsManagedBackupPath(e.CurrentPath))
                    {
                        Debug.WriteLine("还原失败: 当前路径不在收纳目录内 " + e.CurrentPath);
                        LastRestoreError = "备份路径不在当前收纳目录内：" + e.CurrentPath;
                        return false;
                    }
                    bool backupExists = e.IsDir ? Directory.Exists(e.CurrentPath) : File.Exists(e.CurrentPath);
                    bool originalExists = IsSafeRestoreTarget(e.OriginalPath)
                        && (e.IsDir ? Directory.Exists(e.OriginalPath) : File.Exists(e.OriginalPath));
                    if (e.IsCopy)
                    {
                        // 副本模式且原件仍在：备份副本是多余数据，还原即清理；没有回收站时拒绝永久删除。
                        if (originalExists)
                        {
                            if (!backupExists) return true;
                            if (!SameCopyContent(e))
                            {
                                Debug.WriteLine("还原失败: 原件与备份内容不一致，未删除副本 " + e.CurrentPath);
                                LastRestoreError = "原件与备份内容不一致，已保留备份：" + e.CurrentPath;
                                return false;
                            }
                            if (!Launcher.CanUseRecycleBin(e.CurrentPath))
                            {
                                Debug.WriteLine("还原失败: 该位置没有可用回收站，未永久删除副本 " + e.CurrentPath);
                                LastRestoreError = "该位置没有可用回收站，未永久删除副本：" + e.CurrentPath;
                                return false;
                            }
                            bool deleted = Launcher.DeletePath(e.CurrentPath, true);
                            if (!deleted) LastRestoreError = "无法把副本移入回收站，已保留：" + e.CurrentPath;
                            return deleted;
                        }
                        // 原件已不在：不能直接删副本，按搬家项移回原位置。
                    }
                    if (!IsSafeRestoreTarget(e.OriginalPath))
                    {
                        Debug.WriteLine("还原失败: 原始路径不在桌面目录内 " + e.OriginalPath);
                        LastRestoreError = "原始路径不在当前桌面目录内：" + e.OriginalPath;
                        return false;
                    }
                    if (!backupExists) { LastRestoreError = "备份文件已不存在：" + e.CurrentPath; return false; }
                    string dir = Path.GetDirectoryName(e.OriginalPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    string dest = UniqueRestoreTarget(e);
                    if (!IsSafeRestoreTarget(dest)) { LastRestoreError = "还原落点不安全：" + dest; return false; }
                    bool sourceRemoved = e.IsDir ? MoveDirectory(e.CurrentPath, dest) : MoveFile(e.CurrentPath, dest);
                    if (!sourceRemoved)
                    {
                        LastRestoreError = "已复制到桌面，但原备份未能删除（可能被占用）：" + e.CurrentPath;
                        return false;
                    }
                    SuppressAutoStash(dest, e.OriginalPath);
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("还原失败: " + ex.Message);
                    LastRestoreError = "还原失败：" + ex.Message;
                    Paths.LogError(ex);
                    return false;
                }
                finally { EndRestore(); }
            }
        }

        /// <summary>副本还原前核对两份内容；任何无法完整读取或安全比较的情况都返回 false，保留备份。</summary>
        private static bool SameCopyContent(DesktopBackupEntry entry)
        {
            try
            {
                return entry.IsDir
                    ? SameDirectoryContent(entry.OriginalPath, entry.CurrentPath, 0)
                    : SameFileContent(entry.OriginalPath, entry.CurrentPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("副本内容核对失败，保留备份: " + ex.Message);
                return false;
            }
        }

        private static bool SameDirectoryContent(string original, string backup, int depth)
        {
            if (depth > 64 || !Directory.Exists(original) || !Directory.Exists(backup)) return false;
            if (IsReparsePoint(original) || IsReparsePoint(backup)) return false;

            string[] originalFiles = Directory.GetFiles(original);
            string[] backupFiles = Directory.GetFiles(backup);
            if (originalFiles.Length != backupFiles.Length) return false;
            Array.Sort(originalFiles, StringComparer.OrdinalIgnoreCase);
            Array.Sort(backupFiles, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < originalFiles.Length; i++)
            {
                if (!string.Equals(Path.GetFileName(originalFiles[i]), Path.GetFileName(backupFiles[i]), StringComparison.OrdinalIgnoreCase))
                    return false;
                if (!SameFileContent(originalFiles[i], backupFiles[i])) return false;
            }

            string[] originalDirs = Directory.GetDirectories(original);
            string[] backupDirs = Directory.GetDirectories(backup);
            if (originalDirs.Length != backupDirs.Length) return false;
            Array.Sort(originalDirs, StringComparer.OrdinalIgnoreCase);
            Array.Sort(backupDirs, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < originalDirs.Length; i++)
            {
                if (!string.Equals(Path.GetFileName(originalDirs[i]), Path.GetFileName(backupDirs[i]), StringComparison.OrdinalIgnoreCase))
                    return false;
                if (!SameDirectoryContent(originalDirs[i], backupDirs[i], depth + 1)) return false;
            }
            return true;
        }

        private static bool SameFileContent(string original, string backup)
        {
            if (!File.Exists(original) || !File.Exists(backup)) return false;
            if (IsReparsePoint(original) || IsReparsePoint(backup)) return false;
            if (new FileInfo(original).Length != new FileInfo(backup).Length) return false;

            const int bufferSize = 64 * 1024;
            byte[] originalBuffer = new byte[bufferSize];
            byte[] backupBuffer = new byte[bufferSize];
            using (FileStream left = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
            using (FileStream right = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
            {
                for (;;)
                {
                    int leftRead = ReadBlock(left, originalBuffer);
                    int rightRead = ReadBlock(right, backupBuffer);
                    if (leftRead != rightRead) return false;
                    if (leftRead == 0) return true;
                    for (int i = 0; i < leftRead; i++)
                        if (originalBuffer[i] != backupBuffer[i]) return false;
                }
            }
        }

        private static int ReadBlock(FileStream stream, byte[] buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int read = stream.Read(buffer, total, buffer.Length - total);
                if (read <= 0) break;
                total += read;
            }
            return total;
        }

        internal static bool IsManagedBackupPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                string fullPath = Path.GetFullPath(path);
                return IsStrictChildOf(Paths.DesktopBackupDir, fullPath)
                    || IsStrictChildOf(Paths.LegacyStashDir, fullPath);
            }
            catch { return false; }
        }

        private static bool IsStrictChildOf(string dir, string path)
        {
            string root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(root, full, StringComparison.OrdinalIgnoreCase)) return false;
            if (!(full + Path.DirectorySeparatorChar).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            return !HasReparsePointBelow(root, full);
        }

        /// <summary>检查 root 之下（不含 root 自身）是否有重解析点；root 本身是 junction 时仍视为可信起点。</summary>
        private static bool HasReparsePointBelow(string root, string path)
        {
            string current = path;
            while (!string.IsNullOrEmpty(current))
            {
                if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) return false;
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                string parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) return false;
                current = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            return false;
        }

        /// <summary>还原落点：原位置已有同名项时追加 _restored，避免覆盖。</summary>
        private static string UniqueRestoreTarget(DesktopBackupEntry e)
        {
            string dest = e.OriginalPath;
            bool exists = Directory.Exists(dest) || File.Exists(dest);
            if (!exists) return dest;
            string dir = Path.GetDirectoryName(dest);
            string baseName = e.IsDir ? Path.GetFileName(dest) : Path.GetFileNameWithoutExtension(dest);
            string ext = e.IsDir ? string.Empty : Path.GetExtension(dest);
            int i = 1;
            string cand;
            do
            {
                cand = Path.Combine(dir, baseName + "_restored" + (i > 1 ? i.ToString() : "") + ext);
                i++;
            }
            while (File.Exists(cand) || Directory.Exists(cand));
            return cand;
        }

        internal static bool IsSafeRestoreTarget(string path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return false;
            try
            {
                string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                bool drive = full.Length >= 3 && full[1] == ':' && (full[2] == '\\' || full[2] == '/');
                bool unc = full.StartsWith("\\\\", StringComparison.Ordinal) || full.StartsWith("//", StringComparison.Ordinal);
                if (!drive && !unc) return false;
                // 拒绝 NTFS 备用数据流；UNC 路径中任何冒号都属于非法文件名
                if (full.IndexOf(':', drive ? 2 : 0) >= 0) return false;
                string user = Path.GetFullPath(UserDesktop).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string shared = Path.GetFullPath(PublicDesktop).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string root = IsStrictChildOf(user, full) ? user : (IsStrictChildOf(shared, full) ? shared : null);
                return root != null && !HasReparsePointBelow(root, full);
            }
            catch { return false; }
        }

        /// <summary>从清单中移除某条记录（不触碰磁盘文件）。</summary>
        public bool RemoveEntry(DesktopBackupEntry e, out string error)
        {
            error = null;
            if (e == null) return true;
            config.DesktopBackup.Remove(e);
            if (!config.Save("physical.desktop.remove"))
            {
                error = config.DatabaseError;
                return false;
            }
            return true;
        }

        /// <summary>是否存在已收纳备份。</summary>
        public bool HasBackup() { return config.DesktopBackup.Count > 0; }

        /// <summary>
        /// 更新已有备份清单：重新扫描备份目录，以当前实际存在的内容刷新 DesktopBackup
        /// （保留原路径信息，剔除已被手动删除的备份项，补回新落入的条目）。返回更新后的条目数。
        /// </summary>
        public int UpdateBackup()
        {
            lock (OperationLock)
            {
                Dictionary<string, DesktopBackupEntry> existing =
                    new Dictionary<string, DesktopBackupEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (DesktopBackupEntry e in config.DesktopBackup)
                    if (e != null && !string.IsNullOrEmpty(e.CurrentPath)) existing[e.CurrentPath] = e;

                List<DesktopBackupEntry> fresh = new List<DesktopBackupEntry>();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 快捷方式（备份根，历史扁平布局）与普通文件（Files 子目录）
                foreach (string f in SafeFiles(BackupDir))
                    if (!IsTemporaryBackupName(f) && seen.Add(f)) fresh.Add(MatchOrNew(existing, f, IsShortcutFile(f), false));
                foreach (string f in SafeFiles(FileDestDir))
                    if (!IsTemporaryBackupName(f) && seen.Add(f)) fresh.Add(MatchOrNew(existing, f, IsShortcutFile(f), false));
                // 目录（Folders 子目录，仅顶层目录各成一条）
                foreach (string d in SafeDirs(FolderDestDir))
                    if (!IsTemporaryBackupName(d) && seen.Add(d)) fresh.Add(MatchOrNew(existing, d, false, true));

                // 旧版 DesktopStash 或用户自定义旧目录里的现有记录不能因本次重扫而消失。
                foreach (DesktopBackupEntry e in config.DesktopBackup)
                {
                    if (e == null || string.IsNullOrEmpty(e.CurrentPath) || seen.Contains(e.CurrentPath)) continue;
                    bool exists = e.IsDir ? Directory.Exists(e.CurrentPath) : File.Exists(e.CurrentPath);
                    if (exists) { fresh.Add(e); seen.Add(e.CurrentPath); }
                }

                config.DesktopBackup.Clear();
                config.DesktopBackup.AddRange(fresh);
                if (!config.Save("physical.desktop.update")) throw new IOException("备份清单未能保存：" + config.DatabaseError);
                return fresh.Count;
            }
        }

        private static bool IsTemporaryBackupName(string path)
        {
            string name = Path.GetFileName(path) ?? string.Empty;
            return name.IndexOf(".copy-", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf(".restore-", StringComparison.OrdinalIgnoreCase) >= 0
                || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
        }
        private static string[] SafeFiles(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.GetFiles(dir) : new string[0]; }
            catch { return new string[0]; }
        }

        private static string[] SafeDirs(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : new string[0]; }
            catch { return new string[0]; }
        }

        /// <summary>优先复用已有记录；补登项保留未知来源，不能凭同名项推断属于公共桌面。</summary>
        private DesktopBackupEntry MatchOrNew(
            Dictionary<string, DesktopBackupEntry> existing, string path, bool isShortcut, bool isDir)
        {
            DesktopBackupEntry e;
            if (existing.TryGetValue(path, out e)) return e;
            DesktopBackupEntry ne = new DesktopBackupEntry();
            ne.CurrentPath = path;
            ne.IsShortcut = isShortcut;
            ne.IsDir = isDir;
            ne.IsCopy = false;   // 补登的历史条目按搬家处理，避免“还原”误删唯一副本
            return ne;
        }
    }
}
