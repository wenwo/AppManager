using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using System.Xml;

namespace AppManager
{
    /// <summary>
    /// 扫描收录：系统「全部应用」列表(shell:AppsFolder，权威来源) + 桌面快捷方式 + 已收纳备份 + 用户手动添加。
    /// 注册表不再作为来源，仅按名称补充卸载/安装/图标信息；开始菜单仅在 AppsFolder 枚举失败时兜底。
    /// 结果按名称去重（同名合并且保留有效启动目标），并应用分类规则与配置覆盖。
    /// </summary>
    internal class Scanner
    {
        private readonly AppConfig config;
        private const int ShortcutTextCapacity = 32768;
        private static readonly string SelfExecutablePath = ResolveSelfExecutablePath();
        private static readonly Regex RestoreAliasSuffix = new Regex(
            @"_restored[0-9]*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex TrailingIndexSuffix = new Regex(
            @"_[0-9]+\z", RegexOptions.CultureInvariant);

        private static string ResolveSelfExecutablePath()
        {
            try { return Path.GetFullPath(Process.GetCurrentProcess().MainModule.FileName); }
            catch { return string.Empty; }
        }

        /// <summary>判断启动目标是否为当前程序自身（扫描时跳过自己的快捷方式）。</summary>
        internal static bool IsSelfTarget(string target)
        {
            if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(SelfExecutablePath)) return false;
            try
            {
                string path = Path.GetFullPath(target.Trim());
                return string.Equals(path, SelfExecutablePath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // COM 快捷方式解析：IShellLinkW 接口。
        // 注意：COM 接口按 vtable 槽位顺序调用，方法声明顺序必须与 shobjidl_core.h 中
        // IShellLinkW 完全一致（含 Get/Set 的方向与 GetHotkey/SetHotkey/GetShowCmd/SetShowCmd），
        // 顺序错位会导致调用到相邻槽位、参数不匹配进而破坏调用栈（图标路径取回垃圾数据）。
        [ComImport]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        [ClassInterface(ClassInterfaceType.None)]
        private class CShellLink { }

        internal static void SaveShortcut(string path, string target, string description)
        {
            IShellLinkW link = (IShellLinkW)new CShellLink();
            try
            {
                link.SetPath(target);
                link.SetIconLocation(target, 0);
                link.SetDescription(description);
                ((IPersistFile)link).Save(path, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        public Scanner(AppConfig cfg) { config = cfg; }

        // 按名称去重的索引（NormalizeEntryName → 条目）：MergeByName 由 O(n²) 遍历改为 O(1) 查找
        private Dictionary<string, AppInfo> nameIndex;
        private Dictionary<string, AppInfo> launchIndex;
        private List<AddedEntry> addedSnapshot;   // 本次扫描使用的收录快照（界面线程拷贝）

        /// <summary>执行全量扫描，返回去重后的应用列表（在调用线程套用收藏/隐藏/分类覆盖）。</summary>
        public List<AppInfo> ScanAll()
        {
            return ScanAll(true, null);
        }

        /// <summary>
        /// 后台扫描用：applyConfig=false 时不读收藏、隐藏、分类覆盖等界面线程会改写的集合，由调用方回到界面线程后再 ApplyConfig；
        /// added 为界面线程预先拷贝的收录快照（仅无数据库会话使用，为空时读 config.AddedItems）。
        /// </summary>
        internal List<AppInfo> ScanAll(bool applyConfig, List<AddedEntry> added)
        {
            addedSnapshot = added;
            try
            {
            nameIndex = new Dictionary<string, AppInfo>(StringComparer.Ordinal);
            launchIndex = new Dictionary<string, AppInfo>(StringComparer.Ordinal);
            Dictionary<string, AppInfo> dict = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
            // 软件页面只收录软件：以下系统来源中指向文件夹或文档等非程序文件的条目不收录（见 IsSoftwareTarget）
            ScanDesktop(dict);          // 桌面快捷方式（快捷中心来源）
            ScanDesktopBackup(dict);    // 已收纳备份（快捷中心来源）
            ScanAdded(dict);            // 用户手动添加
            int appsFolder = ScanAppsFolder(dict);      // 系统「全部应用」列表（权威来源）
            if (appsFolder == 0) ScanStartMenu(dict);   // 枚举失败时兜底开始菜单
            EnrichFromRegistry(dict);   // 注册表仅补充卸载/安装/图标信息，不新增条目

            List<AppInfo> list = new List<AppInfo>(dict.Values);
            if (config.Database != null) config.Database.PublishCatalog(config, list);
            if (applyConfig) ApplyConfig(list);
            return list;
            }
            finally
            {
                addedSnapshot = null;
            }
        }

        /// <summary>注入用户手动添加的软件/文件/文件夹条目（来源 AddedItems）；路径失效则跳过。</summary>
        private void ScanAdded(Dictionary<string, AppInfo> dict)
        {
            if (config.Database != null) return;
            foreach (AddedEntry e in addedSnapshot ?? (IEnumerable<AddedEntry>)config.AddedItems)
            {
                // 资源记录已建立数据库目录；扫描系统应用时不再展开十万级资源列表。
                if (config.Database != null && e.IsResource) continue;
                if (string.IsNullOrEmpty(e.Path)) continue;
                bool isFolder = e.IsFolder || Directory.Exists(e.Path);
                if (!File.Exists(e.Path) && !Directory.Exists(e.Path)) continue;
                AppInfo a = new AppInfo();
                a.Name = !string.IsNullOrEmpty(e.Name) ? e.Name
                    : (isFolder ? Path.GetFileName(e.Path) : Path.GetFileNameWithoutExtension(e.Path));
                if (string.IsNullOrEmpty(a.Name)) a.Name = e.Path;
                a.TargetPath = e.Path;
                a.Source = "Added";
                a.Key = "add:" + e.Path;
                a.IsFile = true;
                a.IsFolder = isFolder;
                a.DisplayIcon = e.Path;
                a.Category = string.IsNullOrEmpty(e.Category)
                    ? CategoryRules.Classify(a.Name)
                    : e.Category;
                Merge(dict, a);
            }
        }

        // ===== 系统「全部应用」列表（shell:AppsFolder） =====

        /// <summary>AppsFolder 启动目标前缀：打包/UWP 应用以「explorer.exe shell:AppsFolder\&lt;AUMID&gt;」启动。</summary>
        internal const string AppsFolderPrefix = "shell:AppsFolder\\";

        /// <summary>判断启动目标是否为 AppsFolder 定位串（打包/UWP 应用）。</summary>
        internal static bool IsAppsFolderTarget(string target)
        {
            return !string.IsNullOrEmpty(target)
                && target.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 收录系统「全部应用」列表（shell:AppsFolder，权威且已去重）作为软件来源。
        /// 桌面应用的解析路径为可执行文件路径；打包/UWP 应用无文件路径，以 shell:AppsFolder\&lt;AUMID&gt; 作为启动目标。
        /// 返回枚举到的条目数（0 表示枚举失败，调用方回退开始菜单扫描）。
        /// </summary>
        /// <summary>返回 AppsFolder 收录的条目数；枚举不完整时返回 0，让调用方补扫开始菜单（按名称去重，不会重复）。</summary>
        private int ScanAppsFolder(Dictionary<string, AppInfo> dict)
        {
            bool complete;
            List<string[]> items = EnumerateAppsFolder(out complete);
            foreach (string[] it in items)
            {
                string name = it[0];
                string id = ResolveKnownFolderPath(it[1]);
                if (IsNonAppEntry(name, id)) continue;

                AppInfo app = new AppInfo();
                app.Name = name;
                app.Source = "AppsFolder";
                app.Key = "af:" + NormalizeEntryName(name);
                app.Category = CategoryRules.Classify(name);
                app.LinkTarget = it[2];

                if (!string.IsNullOrEmpty(id) && Directory.Exists(id))
                {
                    app.TargetPath = id;
                    app.DisplayIcon = id;
                    app.IsFile = true;
                    app.IsFolder = true;
                }
                else if (!string.IsNullOrEmpty(id) && File.Exists(id))
                {
                    app.TargetPath = id;
                    app.DisplayIcon = id;
                    // exe/lnk 视为软件；其余文件（非文档类，已过滤）按文件条目处理
                    string ext = Path.GetExtension(id).ToLowerInvariant();
                    if (ext != ".exe" && ext != ".lnk") app.IsFile = true;
                }
                else if (!string.IsNullOrEmpty(id))
                {
                    app.IsUwp = true;
                    app.TargetPath = AppsFolderPrefix + id;
                }
                else
                {
                    continue;   // 无解析路径，无法启动
                }
                if (!IsSoftwareTarget(app)) continue;
                MergeByName(dict, app);
            }
            return complete ? items.Count : 0;
        }

        /// <summary>程序类入口：可执行文件、脚本、管理工具、ClickOnce 与快捷方式（含 Steam 等协议游戏的 .url）。</summary>
        private static readonly string[] ProgramExt =
            { ".exe", ".com", ".bat", ".cmd", ".vbs", ".jar", ".ahk", ".lnk", ".url", ".appref-ms", ".msc", ".cpl" };

        /// <summary>启动文件：程序与快捷方式。手动登记里按软件对待，不当作可删除、可剪切、可改磁盘名的普通文件。</summary>
        private static readonly string[] LauncherExt = { ".exe", ".lnk", ".url", ".appref-ms" };

        /// <summary>路径是否为启动文件（exe/lnk/url/appref-ms）；按扩展名判断，非法路径字符不抛异常。</summary>
        internal static bool IsLauncherPath(string path)
        {
            return HasExtension(path, LauncherExt);
        }

        private static bool HasExtension(string path, string[] extensions)
        {
            if (string.IsNullOrEmpty(path)) return false;
            int dot = path.LastIndexOf('.'), slash = path.LastIndexOfAny(new char[] { '\\', '/' });
            if (dot <= slash) return false;
            string ext = path.Substring(dot);
            foreach (string candidate in extensions)
                if (string.Equals(ext, candidate, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// 扫描只收录软件：程序、协议地址与打包应用照常收录；目标为文件夹或文档等非程序文件的条目（文件夹/文档快捷方式等）不收录。
        /// 文件与文件夹统一在资源页面管理。internal 供回归测试。
        /// </summary>
        internal static bool IsSoftwareTarget(AppInfo app)
        {
            if (app == null) return false;
            if (app.IsUwp || !app.IsFile) return true;
            string target = app.TargetPath;
            if (app.IsFolder || string.IsNullOrEmpty(target)) return false;
            if (target.IndexOf("://", StringComparison.Ordinal) >= 0) return true;
            return HasExtension(target, ProgramExt);
        }

        /// <summary>Windows 系统应用包的发布者标识（设置、入门等随系统提供的打包应用）。</summary>
        private const string SystemPackagePublisher = "_cw5n1h2txyewy!";

        private static readonly string WindowsDirPrefix = ResolveWindowsDirPrefix();

        private static string ResolveWindowsDirPrefix()
        {
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                return string.IsNullOrEmpty(dir) ? string.Empty : dir.TrimEnd('\\') + "\\";
            }
            catch (Exception ex)
            {
                // 取不到 Windows 目录时只按 shell 虚拟项和系统应用包识别系统工具
                Debug.WriteLine("读取 Windows 目录失败: " + ex.Message);
                return string.Empty;
            }
        }

        /// <summary>
        /// MSI 安装缓存目录：「播发」快捷方式解析出的目标是这里的图标占位程序（Windows\Installer\{产品码}\xxx.exe），
        /// 对应的是用户安装的软件，不是系统工具。
        /// </summary>
        private static readonly string InstallerCachePrefix =
            WindowsDirPrefix.Length == 0 ? string.Empty : WindowsDirPrefix + "Installer\\";

        /// <summary>
        /// 是否为 Windows 自带的系统工具或组件（命令提示符、注册表编辑器、控制面板、设置等），区别于用户安装的软件。
        /// 按实际启动目标判断，不靠名称表：程序位于 Windows 目录（MSI 安装缓存除外）、目标是 shell 虚拟项（::{CLSID}），或属于系统应用包。
        /// 目标未知的条目（应用商店应用、解析不出目标的快捷方式）不算系统组件。internal 供回归测试。
        /// </summary>
        internal static bool IsSystemComponent(AppInfo app)
        {
            if (app == null) return false;
            string target = app.TargetPath ?? string.Empty;
            string path;
            if (IsAppsFolderTarget(target))
            {
                if (target.IndexOf(SystemPackagePublisher, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                path = app.LinkTarget ?? string.Empty;
            }
            else
            {
                // 指向应用商店应用的快捷方式目标是 explorer.exe 或为空，不能按路径判断
                if (app.IsUwp) return false;
                path = string.IsNullOrEmpty(app.LinkTarget) ? target : app.LinkTarget;
            }
            path = path.Trim();
            if (path.Length == 0) return false;
            if (path.StartsWith("::", StringComparison.Ordinal)) return true;
            if (WindowsDirPrefix.Length == 0 || !path.StartsWith(WindowsDirPrefix, StringComparison.OrdinalIgnoreCase)) return false;
            return !path.StartsWith(InstallerCachePrefix, StringComparison.OrdinalIgnoreCase);
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

        internal static string KnownFolderPath(Guid folder)
        {
            IntPtr raw = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(folder, 0, IntPtr.Zero, out raw) != 0 || raw == IntPtr.Zero) return null;
                return Marshal.PtrToStringUni(raw);
            }
            catch (Exception) { return null; }
            finally { if (raw != IntPtr.Zero) Marshal.FreeCoTaskMem(raw); }
        }

        /// <summary>
        /// AppsFolder 对 Program Files、System32 等位置下的 Win32 程序返回“{已知文件夹GUID}\相对路径”而不是真实路径；
        /// 不还原就会因文件“不存在”被当成 UWP：图标发糊、显示为打包应用、排除自身失效。还原后路径不存在时保持原值。
        /// </summary>
        internal static string ResolveKnownFolderPath(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length < 40 || id[0] != '{' || id[37] != '}' || id[38] != '\\') return id;
            Guid folder;
            try { folder = new Guid(id.Substring(0, 38)); }
            catch (FormatException) { return id; }
            try
            {
                string folderPath = KnownFolderPath(folder);
                if (string.IsNullOrEmpty(folderPath)) return id;
                string resolved = Path.Combine(folderPath, id.Substring(39));
                return File.Exists(resolved) || Directory.Exists(resolved) ? resolved : id;
            }
            catch (Exception) { return id; }
        }

        /// <summary>
        /// 枚举系统「全部应用」列表，返回 (显示名, 解析路径) 数组。
        /// 打包/UWP 应用的解析路径为 AppUserModelID（如 Chrome、cn.apifox.app）；
        /// 传统桌面应用的解析路径为可执行文件路径。失败时返回空列表。
        /// </summary>
        /// <summary>complete=false 表示枚举中途失败，结果只是一部分，调用方需要补扫开始菜单。</summary>
        private static List<string[]> EnumerateAppsFolder(out bool complete)
        {
            complete = false;
            List<string[]> result = new List<string[]>();
            object shell = null;
            object folder = null;
            object items = null;
            try
            {
                Type shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return result;
                shell = Activator.CreateInstance(shellType);
                folder = shellType.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shell,
                    new object[] { "shell:AppsFolder" });
                if (folder == null) return result;
                Type folderType = folder.GetType();
                items = folderType.InvokeMember("Items", BindingFlags.InvokeMethod, null, folder, null);
                if (items == null) return result;
                Type itemsType = items.GetType();
                int count = Convert.ToInt32(itemsType.InvokeMember("Count", BindingFlags.GetProperty, null, items, null),
                    CultureInfo.InvariantCulture);
                for (int i = 0; i < count; i++)
                {
                    object item = null;
                    try
                    {
                        item = itemsType.InvokeMember("Item", BindingFlags.InvokeMethod, null, items, new object[] { i });
                        if (item == null) continue;
                        Type itemType = item.GetType();
                        string name = Convert.ToString(itemType.InvokeMember("Name", BindingFlags.GetProperty, null, item, null),
                            CultureInfo.InvariantCulture);
                        string id = Convert.ToString(itemType.InvokeMember("Path", BindingFlags.GetProperty, null, item, null),
                            CultureInfo.InvariantCulture);
                        if (!string.IsNullOrEmpty(name))
                            result.Add(new string[] { name, id ?? string.Empty, ReadLinkTarget(itemType, item) });
                    }
                    catch (Exception ex)
                    {
                        // 单项读取失败只跳过这一项，不能打断整个枚举（否则后续软件全部丢失）
                        Debug.WriteLine("读取 AppsFolder 条目失败: " + ex.Message);
                    }
                    finally
                    {
                        ReleaseCom(item);
                    }
                }
                complete = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("枚举 AppsFolder 失败: " + ex.Message);
            }
            finally
            {
                // 逐个释放 COM 引用，避免枚举数百条目时 RCW 堆积（原实现仅释放 shell）
                ReleaseCom(items);
                ReleaseCom(folder);
                ReleaseCom(shell);
            }
            return result;
        }

        /// <summary>
        /// 「全部应用」条目实际启动的程序路径（任务管理器 → taskmgr.exe、Excel → EXCEL.EXE）；打包应用没有该属性，返回空串。
        /// 只用于区分系统自带工具，读取失败按“未知”处理，不能因此丢掉条目。
        /// </summary>
        private static string ReadLinkTarget(Type itemType, object item)
        {
            try
            {
                return Convert.ToString(itemType.InvokeMember("ExtendedProperty", BindingFlags.InvokeMethod, null, item,
                    new object[] { "System.Link.TargetParsingPath" }), CultureInfo.InvariantCulture) ?? string.Empty;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("读取 AppsFolder 条目链接目标失败: " + ex.Message);
                return string.Empty;
            }
        }

        /// <summary>释放单个 COM 引用；非 COM 对象或释放失败时静默忽略。</summary>
        private static void ReleaseCom(object o)
        {
            if (o == null) return;
            try { Marshal.ReleaseComObject(o); }
            catch { }
        }

        // 明显非应用项（文档/帮助/网址/卸载器等）名称片段
        private static readonly string[] NonAppNameFragments = new string[]
        {
            "release note", "faq", "manual", "documentation", "readme", "website",
            "getting started", "install additional", "帮助", "使用说明", "说明文档"
        };

        /// <summary>
        /// 判断「全部应用」条目是否为明显非应用项：虚拟项（此电脑等）、网址、文档、卸载器等。
        /// 这些虽出现在系统列表中，但不属于可启动的软件，应在软件列表中剔除。
        /// </summary>
        internal static bool IsNonAppEntry(string name, string path)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (!string.IsNullOrEmpty(path) && path.StartsWith("::", StringComparison.Ordinal)) return true;
            if (IsUrl(name) || IsUrl(path)) return true;
            string n = name.ToLowerInvariant();
            if (n.StartsWith("卸载") || n.StartsWith("uninstall")) return true;
            if (IsDocumentPath(path)) return true;
            for (int i = 0; i < NonAppNameFragments.Length; i++)
                if (n.IndexOf(NonAppNameFragments[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>是否为文档/说明类文件路径（.html/.txt 等），供非应用项判定使用。</summary>
        private static bool IsDocumentPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".html": case ".htm": case ".txt": case ".pdf": case ".chm":
                case ".doc": case ".docx": case ".rtf": case ".md": case ".log":
                    return true;
            }
            return false;
        }

        // ===== 注册表（仅作信息补充） =====

        /// <summary>
        /// 从注册表卸载键读取卸载/安装/图标信息，按名称合并到已有条目；注册表不再作为独立来源新增条目。
        /// </summary>
        private void EnrichFromRegistry(Dictionary<string, AppInfo> dict)
        {
            if (dict.Count == 0) return;
            Dictionary<string, AppInfo> byName = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
            RegistryHive[] hives = new RegistryHive[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser };
            // 64 位系统：Registry64 视图下两个路径已分别覆盖 64/32 位卸载键，
            // 再开 Registry32 视图只是重复枚举同一批键（32 位视图 + 普通路径 ≡ 64 位视图 + WOW6432Node）
            RegistryView[] views = Environment.Is64BitOperatingSystem
                ? new RegistryView[] { RegistryView.Registry64 }
                : new RegistryView[] { RegistryView.Registry32 };
            string[] paths = Environment.Is64BitOperatingSystem
                ? new string[]
                {
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
                }
                : new string[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" };
            foreach (RegistryHive hive in hives)
            {
                foreach (RegistryView view in views)
                {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                    {
                        foreach (string p in paths)
                            CollectUninstallKey(baseKey, p, byName);
                    }
                }
            }
            foreach (AppInfo exist in dict.Values)
            {
                string norm = NormalizeEntryName(exist.Name);
                if (norm.Length == 0) continue;
                AppInfo reg;
                if (!byName.TryGetValue(norm, out reg)) continue;
                if (string.IsNullOrEmpty(exist.UninstallString)) exist.UninstallString = reg.UninstallString;
                if (string.IsNullOrEmpty(exist.InstallLocation)) exist.InstallLocation = reg.InstallLocation;
                if (string.IsNullOrEmpty(exist.DisplayIcon)) exist.DisplayIcon = reg.DisplayIcon;
            }
        }

        /// <summary>读取卸载键，按归一化名称收集卸载/安装/图标信息（同名以先到者为准）。</summary>
        private void CollectUninstallKey(RegistryKey root, string sub, Dictionary<string, AppInfo> byName)
        {
            RegistryKey key;
            try { key = root.OpenSubKey(sub); }
            catch { return; }
            if (key == null) return;
            using (key)
            {
                string[] names;
                try { names = key.GetSubKeyNames(); }
                catch { return; }
                foreach (string childName in names)
                {
                    RegistryKey child;
                    try { child = key.OpenSubKey(childName); }
                    catch { continue; }
                    if (child == null) continue;
                    using (child)
                    {
                        string name = SafeStr(child.GetValue("DisplayName"));
                        if (string.IsNullOrEmpty(name)) continue;
                        // 跳过 Windows 更新/补丁与系统组件
                        if (childName.StartsWith("KB", StringComparison.OrdinalIgnoreCase) && IsUpdate(name)) continue;
                        if (SafeStr(child.GetValue("SystemComponent")) == "1") continue;
                        string norm = NormalizeEntryName(name);
                        if (norm.Length == 0 || byName.ContainsKey(norm)) continue;

                        AppInfo app = new AppInfo();
                        app.Name = name;
                        app.Source = "Registry";
                        app.DisplayIcon = SafeStr(child.GetValue("DisplayIcon"));
                        app.InstallLocation = SafeStr(child.GetValue("InstallLocation"));
                        app.UninstallString = SafeStr(child.GetValue("UninstallString"));
                        byName[norm] = app;
                    }
                }
            }
        }

        /// <summary>归一化名称：转小写并剔除非字母数字字符，便于宽松匹配。</summary>
        private static string NormalizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = char.ToLowerInvariant(name[i]);
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c > 127)
                    sb.Append(c);
            }
            return sb.ToString();
        }

        // ===== 开始菜单 =====

        private void ScanStartMenu(Dictionary<string, AppInfo> dict)
        {
            string user = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
            ScanShortcuts(user, dict, "StartMenu", true, false);
            ScanShortcuts(common, dict, "StartMenu", true, false);
        }

        /// <summary>
        /// 扫描目录内快捷方式并收录，按名称去重（同名合并且保留有效启动目标），
        /// 避免同一软件经桌面/开始菜单/收纳目录等多来源重复出现。
        /// </summary>
        private void ScanShortcuts(string folder, Dictionary<string, AppInfo> dict, string source, bool recursive, bool currentDesktop)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                foreach (string f in Directory.EnumerateFiles(folder, "*.*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
                    AddShortcut(dict, f, source, currentDesktop);
            }
            catch { }
        }

        private void AddShortcut(Dictionary<string, AppInfo> dict, string file, string source, bool currentDesktop)
        {
            if (!string.Equals(Path.GetExtension(file), ".lnk", StringComparison.OrdinalIgnoreCase)) return;
            AppInfo app = ResolveShortcut(file, source);
            if (app == null) return;
            app.IsCurrentDesktopShortcut = currentDesktop;
            // 失效剔除：目标不存在则剔除；UWP 恒有效，协议定位串（如 steam://）恒有效
            if (!IsAliveTarget(app.TargetPath, app.IsUwp)) return;
            if (!IsSoftwareTarget(app)) return;   // 文件夹/文档快捷方式不收录，文件统一在资源页面管理
            if (string.IsNullOrEmpty(app.Category)) app.Category = CategoryRules.Classify(app.Name);
            MergeByName(dict, app);
        }

        internal static AppInfo ResolveShortcut(string path, string source)
        {
            IShellLinkW link = null;
            try
            {
                link = (IShellLinkW)new CShellLink();
                IPersistFile pf = (IPersistFile)link;
                pf.Load(path, 0);

                StringBuilder sb = new StringBuilder(ShortcutTextCapacity);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string target = sb.ToString().Trim();

                StringBuilder args = new StringBuilder(ShortcutTextCapacity);
                link.GetArguments(args, args.Capacity);
                string a = args.ToString();

                StringBuilder iconLoc = new StringBuilder(ShortcutTextCapacity);
                int iconIdx;
                link.GetIconLocation(iconLoc, iconLoc.Capacity, out iconIdx);
                string iconPath = iconLoc.ToString();

                AppInfo app = new AppInfo();
                app.LaunchArguments = a.Trim();
                try { app.ShortcutLastWriteTimeUtc = File.GetLastWriteTimeUtc(path); } catch { }
                app.ShortcutPath = path;
                app.Name = CanonicalShortcutName(Path.GetFileNameWithoutExtension(path));
                app.Source = source;
                app.IsDesktop = (source == "Desktop");
                app.Key = "lnk:" + path;

                if (string.IsNullOrEmpty(target))
                {
                    // AppsFolder/UWP：目标为空，视为 UWP，不剔除
                    app.IsUwp = true;
                    app.TargetPath = string.Empty;
                    app.DisplayIcon = path;
                }
                else
                {
                    app.TargetPath = target;
                    string tlow = target.ToLowerInvariant();
                    if (tlow.EndsWith("explorer.exe") && a.IndexOf("shell:appsfolder", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        app.IsUwp = true;
                        app.DisplayIcon = path;
                    }
                    else
                    {
                        // 区分软件 / 文件 / 文件夹，供右键菜单与失效判定使用
                        if (Directory.Exists(target)) { app.IsFile = true; app.IsFolder = true; }
                        else if (!tlow.EndsWith(".exe")) { app.IsFile = true; }

                        if (!string.IsNullOrEmpty(iconPath)) app.DisplayIcon = iconPath + "," + iconIdx;
                        else app.DisplayIcon = target;
                    }
                }
                return app;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("解析快捷方式失败 " + path + ": " + ex.Message);
                return null;
            }
            finally
            {
                if (link != null) Marshal.FinalReleaseComObject(link);
            }
        }

        /// <summary>
        /// 判断条目目标是否有效：UWP 恒有效；协议定位串（含 "://"，如 http://、steam://）恒有效；
        /// 文件/文件夹需真实存在。
        /// 说明：协议快捷方式的目标不是磁盘路径，若按 File.Exists 判定会被误判失效而从列表剔除，
        /// 故对任何含 "://" 的目标一律放行。
        /// </summary>
        internal static bool IsAliveTarget(string target, bool isUwp)
        {
            if (isUwp) return true;
            if (string.IsNullOrEmpty(target)) return false;
            if (target.IndexOf("://", StringComparison.Ordinal) >= 0) return true;
            return File.Exists(target) || Directory.Exists(target);
        }

        /// <summary>是否为 http/https/ftp 网址字符串（供非应用项过滤与显示兜底使用）。</summary>
        internal static bool IsUrl(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 模糊匹配：先「归一化包含」再「子序列跳字」（容错拼写不完整）。
        /// 归一化会剔除非字母数字字符（保留中日韩等），使「vscode」「vs code」「vs-code」等价，
        /// 因此「vscode」可搜到「Visual Studio Code」。空关键词恒命中，不区分大小写。
        /// </summary>
        internal static bool FuzzyMatch(string text, string keyword)
        {
            if (string.IsNullOrEmpty(keyword)) return true;
            if (string.IsNullOrEmpty(text)) return false;
            string k = NormalizeSearch(keyword);
            if (k.Length == 0) return true;      // 关键词仅由标点/空白组成，视为无约束
            return FuzzyMatchNormalized(text, k);
        }

        /// <summary>搜索关键词的归一化形式：一次搜索里只算一遍，配合 FuzzyMatchNormalized 复用。</summary>
        internal static string NormalizeSearch(string keyword)
        {
            return NormalizeName(keyword);
        }

        /// <summary>关键词已经归一化时的模糊匹配，判定规则与 FuzzyMatch 相同。internal 供搜索复用。</summary>
        internal static bool FuzzyMatchNormalized(string text, string normalizedKeyword)
        {
            if (string.IsNullOrEmpty(normalizedKeyword)) return true;
            if (string.IsNullOrEmpty(text)) return false;
            string k = normalizedKeyword;
            string t = NormalizeName(text);
            if (t.Length == 0) return false;
            if (t.IndexOf(k, StringComparison.Ordinal) >= 0) return true;
            int ti = 0;
            for (int ki = 0; ki < k.Length; ki++)
            {
                int found = t.IndexOf(k[ki], ti);
                if (found < 0) return false;
                ti = found + 1;
            }
            return true;
        }

        // ===== 桌面 =====

        private void ScanDesktop(Dictionary<string, AppInfo> dict)
        {
            string desk = DesktopOrganizer.UserDesktop;
            string common = DesktopOrganizer.PublicDesktop;
            // 桌面只扫顶层：递归遍历会把用户放在桌面的工程目录整棵扫进来，耗时且产生噪音条目
            ScanShortcuts(desk, dict, "Desktop", false, true);
            ScanShortcuts(common, dict, "Desktop", false, true);
        }

        private void ScanDesktopBackup(Dictionary<string, AppInfo> dict)
        {
            // 新版收纳目录 + 旧版 DesktopStash（升级后旧收纳的快捷方式也要能在快捷中心看到）
            // 收纳的快捷方式都平铺在收纳目录根下；Files/Folders 子目录里是整理时搬入的用户文件和文件夹。
            // 只扫根目录：递归会在每次扫描时遍历整棵用户目录（如 node_modules），还会把其中的 .lnk 误当成快捷中心条目，
            // 遇到无权限子目录时整个枚举中断，所有已收纳快捷方式一起从列表消失。
            if (Directory.Exists(Paths.DesktopBackupDir))
                ScanShortcuts(Paths.DesktopBackupDir, dict, "Desktop", false, false);
            if (Directory.Exists(Paths.LegacyStashDir))
            {
                ScanShortcuts(Paths.LegacyStashDir, dict, "Desktop", false, false);
                // 旧版 DesktopStash 可能保留了子目录结构：按收纳清单逐条解析快捷方式，不递归整个目录
                List<DesktopBackupEntry> entries;
                try { entries = new List<DesktopBackupEntry>(config.DesktopBackup); }
                catch (InvalidOperationException) { entries = new List<DesktopBackupEntry>(); }   // 界面线程正在修改清单
                string prefix = Path.GetFullPath(Paths.LegacyStashDir).TrimEnd('\\') + "\\";
                foreach (DesktopBackupEntry e in entries)
                {
                    if (e == null || e.IsDir || string.IsNullOrEmpty(e.CurrentPath)) continue;
                    if (!e.CurrentPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    try { if (File.Exists(e.CurrentPath)) AddShortcut(dict, e.CurrentPath, "Desktop", false); }
                    catch (Exception ex) { Paths.LogError(ex); }
                }
            }
        }

        // ===== 去重与配置 =====

        private void Merge(Dictionary<string, AppInfo> dict, AppInfo app)
        {
            if (IsSelfTarget(app.TargetPath)) return;
            string k = app.DisplayKey();
            AppInfo exist;
            if (dict.TryGetValue(k, out exist))
            {
                MergeDetails(exist, app);
            }
            else
            {
                dict[k] = app;
                RegisterNameIndex(app);
                RegisterLaunchIndex(app);
            }
        }

        private static void MergeDetails(AppInfo exist, AppInfo app)
        {
            if (string.IsNullOrEmpty(exist.UninstallString) && !string.IsNullOrEmpty(app.UninstallString))
                exist.UninstallString = app.UninstallString;
            if (string.IsNullOrEmpty(exist.InstallLocation) && !string.IsNullOrEmpty(app.InstallLocation))
                exist.InstallLocation = app.InstallLocation;
            if (string.IsNullOrEmpty(exist.DisplayIcon) && !string.IsNullOrEmpty(app.DisplayIcon))
                exist.DisplayIcon = app.DisplayIcon;
            if (app.IsDesktop) exist.IsDesktop = true;
        }

        /// <summary>
        /// 按名称收录（收纳目录专用）：与已有条目同名（忽略大小写与重名后缀）时不新增条目，
        /// 仅把缺失的卸载/安装信息与桌面来源标记合并到已有条目，避免同一软件出现两条。
        /// </summary>
        private void MergeByName(Dictionary<string, AppInfo> dict, AppInfo app)
        {
            if (IsSelfTarget(app.TargetPath)) return;
            string launch = LaunchIdentity(app);
            AppInfo sameLaunch;
            if (launch != null && launchIndex != null && launchIndex.TryGetValue(launch, out sameLaunch))
            {
                MergeShortcut(dict, sameLaunch, app);
                return;
            }
            string name = NormalizeEntryName(app.Name);
            // 只在软件/快捷方式之间按名称去重：文件、文件夹（含指向文档的快捷方式）同名不代表同一个程序
            if (name.Length > 0 && !app.IsFile)
            {
                AppInfo exist;
                if (nameIndex != null && nameIndex.TryGetValue(name, out exist))
                {
                    MergeShortcut(dict, exist, app);
                    return;
                }
            }
            // 同键已存在时按 Merge 合并字段，不能直接覆盖：被覆盖的旧对象会留在名称索引里继续吞掉同名条目
            Merge(dict, app);
        }

        private void MergeShortcut(Dictionary<string, AppInfo> dict, AppInfo exist, AppInfo candidate)
        {
            if (ShouldAdoptCandidateIdentity(exist, candidate))
            {
                exist.Key = candidate.Key;
                MergeDetails(exist, candidate);
                return;
            }
            if (PreferShortcut(exist, candidate)) ReplaceLaunch(dict, exist, candidate);
            else MergeDetails(exist, candidate);
        }

        private static bool ShouldAdoptCandidateIdentity(AppInfo exist, AppInfo candidate)
        {
            if (exist == null || candidate == null || string.IsNullOrEmpty(candidate.ShortcutPath)) return false;
            if (exist.IsCurrentDesktopShortcut != candidate.IsCurrentDesktopShortcut)
                return exist.IsCurrentDesktopShortcut;
            return !exist.IsCurrentDesktopShortcut && !string.IsNullOrEmpty(exist.ShortcutPath)
                && candidate.ShortcutLastWriteTimeUtc < exist.ShortcutLastWriteTimeUtc;
        }

        private static bool PreferShortcut(AppInfo exist, AppInfo candidate)
        {
            if (candidate == null || exist == null) return false;
            if (candidate.IsCurrentDesktopShortcut != exist.IsCurrentDesktopShortcut)
                return candidate.IsCurrentDesktopShortcut;
            return candidate.ShortcutLastWriteTimeUtc > exist.ShortcutLastWriteTimeUtc;
        }

        private void ReplaceLaunch(Dictionary<string, AppInfo> dict, AppInfo exist, AppInfo candidate)
        {
            string oldDisplay = exist.DisplayKey();
            string oldLaunch = LaunchIdentity(exist);
            exist.TargetPath = candidate.TargetPath;
            exist.ShortcutPath = candidate.ShortcutPath;
            exist.DisplayIcon = string.IsNullOrEmpty(candidate.DisplayIcon) ? exist.DisplayIcon : candidate.DisplayIcon;
            exist.Source = candidate.Source;
            exist.IsUwp = candidate.IsUwp;
            exist.IsFile = candidate.IsFile;
            exist.IsFolder = candidate.IsFolder;
            exist.LaunchArguments = candidate.LaunchArguments;
            exist.LinkTarget = candidate.LinkTarget;
            exist.ShortcutLastWriteTimeUtc = candidate.ShortcutLastWriteTimeUtc;
            exist.IsCurrentDesktopShortcut = candidate.IsCurrentDesktopShortcut;
            MergeDetails(exist, candidate);
            string newDisplay = exist.DisplayKey();
            AppInfo indexed;
            if (!string.Equals(oldDisplay, newDisplay, StringComparison.OrdinalIgnoreCase)
                && dict.TryGetValue(oldDisplay, out indexed) && ReferenceEquals(indexed, exist))
            {
                dict.Remove(oldDisplay);
                dict[newDisplay] = exist;
            }
            if (launchIndex != null && !string.Equals(oldLaunch, LaunchIdentity(exist), StringComparison.Ordinal))
            {
                AppInfo launchSource;
                if (oldLaunch != null && launchIndex.TryGetValue(oldLaunch, out launchSource) && ReferenceEquals(launchSource, exist))
                    launchIndex.Remove(oldLaunch);
                RegisterLaunchIndex(exist);
            }
        }

        /// <summary>把条目登记到名称去重索引（首个同名条目优先，与 MergeByName 的顺序语义一致）。</summary>
        private void RegisterNameIndex(AppInfo app)
        {
            // 文件/文件夹条目不进名称索引：收纳目录里叫“Python”的文件夹不能吞掉 Python 这个软件
            if (nameIndex == null || app == null || app.IsFile) return;
            string name = NormalizeEntryName(app.Name);
            if (name.Length > 0 && !nameIndex.ContainsKey(name)) nameIndex[name] = app;
        }

        private void RegisterLaunchIndex(AppInfo app)
        {
            string identity = LaunchIdentity(app);
            if (launchIndex != null && identity != null && !launchIndex.ContainsKey(identity)) launchIndex[identity] = app;
        }

        private static string LaunchIdentity(AppInfo app)
        {
            if (app == null || app.IsFile || string.IsNullOrEmpty(app.TargetPath)) return null;
            string target = app.TargetPath.Trim();
            if (target.Length == 0) return null;
            try
            {
                if (!IsAppsFolderTarget(target)) target = Path.GetFullPath(target);
            }
            catch { return null; }
            return target.ToUpperInvariant() + "\0" + (app.LaunchArguments ?? string.Empty).Trim();
        }

        internal static bool SameLaunchIdentity(AppInfo left, AppInfo right)
        {
            string a = LaunchIdentity(left), b = LaunchIdentity(right);
            return a != null && string.Equals(a, b, StringComparison.Ordinal);
        }

        /// <summary>条目名称归一化（去重比较用）：先剔除重名后缀，再转小写去符号。</summary>
        internal static string NormalizeEntryName(string name)
        {
            return NormalizeName(StripIndexSuffix(name));
        }

        /// <summary>两个名称按收纳去重规则是否视为同一条目。</summary>
        internal static bool IsSameEntryName(string a, string b)
        {
            string na = NormalizeEntryName(a);
            return na.Length > 0 && na == NormalizeEntryName(b);
        }

        /// <summary>
        /// 还原快捷方式冲突时追加的显示后缀：先剥离尾部 _数字（仅当其后露出还原后缀），
        /// 再剥离 _restored / _restored数字；如「微信_restored2_1」→「微信」。
        /// 不使用通用 StripIndexSuffix，避免改变「Chrome_1」等正常显示名。
        /// </summary>
        internal static string CanonicalShortcutName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            string value = name;
            for (int guard = 0; guard < 16; guard++)
            {
                Match trailing = TrailingIndexSuffix.Match(value);
                if (!trailing.Success) break;
                string stem = value.Substring(0, trailing.Index);
                if (!RestoreAliasSuffix.IsMatch(stem)) break;
                value = stem;
            }
            Match alias = RestoreAliasSuffix.Match(value);
            if (!alias.Success || alias.Index == 0) return name;
            return value.Substring(0, alias.Index);
        }

        /// <summary>
        /// 去除重名时系统追加的序号后缀：如「名称 (2)」「名称_1」「名称-1」。
        /// 注意：不处理「名称 1」（空格+数字）——该形式基本是软件版本号（如 Navicat Premium 16），
        /// 裁剪会把不同版本误判为同一条目并合并，导致软件丢失。
        /// 仅用于显示与去重比较，不改变备份清单与还原逻辑；无后缀时原样返回。
        /// </summary>
        internal static string StripIndexSuffix(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            string s = name.Trim();

            // 形如 "名称 (2)" / "名称(2)"
            if (s.EndsWith(")", StringComparison.Ordinal))
            {
                int open = s.LastIndexOf('(');
                if (open > 0)
                {
                    string inner = s.Substring(open + 1, s.Length - open - 2).Trim();
                    if (IsDigits(inner))
                    {
                        string stem = s.Substring(0, open).TrimEnd();
                        if (stem.Length > 0) return stem;
                    }
                }
                return s;
            }

            // 形如 "名称_1" / "名称-1"
            int i = s.Length;
            while (i > 0 && s[i - 1] >= '0' && s[i - 1] <= '9') i--;
            if (i > 0 && i < s.Length)
            {
                char sep = s[i - 1];
                if (sep == '_' || sep == '-')
                {
                    string stem = s.Substring(0, i - 1).TrimEnd();
                    if (stem.Length > 0) return stem;
                }
            }
            return s;
        }

        private static bool IsDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
                if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        internal void ApplyConfig(List<AppInfo> list)
        {
            HashSet<string> favorites = new HashSet<string>(config.Favorites, StringComparer.Ordinal);
            HashSet<string> hidden = new HashSet<string>(config.Hidden, StringComparer.Ordinal);
            foreach (AppInfo a in list)
            {
                // 旧版配置用「名称归一化 id」记录，导入时写成 af:<id>；路径键对不上时按名称回退匹配
                string legacyKey = "af:" + NormalizeEntryName(a.Name);
                a.IsFavorite = favorites.Contains(a.Key) || favorites.Contains(legacyKey);
                a.IsHidden = hidden.Contains(a.Key) || hidden.Contains(legacyKey);
                string ov;
                if (config.CategoryOverride.TryGetValue(a.Key, out ov) && !string.IsNullOrEmpty(ov))
                    a.Category = ov;
                else if (config.CategoryOverride.TryGetValue(legacyKey, out ov) && !string.IsNullOrEmpty(ov))
                    a.Category = ov;
            }
        }

        private static string SafeStr(object v)
        {
            return v == null ? string.Empty : v.ToString().Trim();
        }

        private static bool IsUpdate(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("update") || n.Contains("security") || n.Contains("修补") || n.Contains("更新");
        }
    }

    /// <summary>
    /// 扫描结果磁盘缓存：把最近一次全量扫描的条目写到 scan.cache.xml，
    /// 启动时先展示缓存数据再后台重扫，避免首屏长时间空等。
    /// 写入走 .tmp + File.Replace 原子替换；读取失败直接放弃，不影响正常启动。
    /// 收藏/隐藏/分类覆盖等配置不在这里持久化，加载后由 Scanner.ApplyConfig 重新套用。
    /// </summary>
    internal static class ScanCache
    {
        private static string CachePath { get { return Path.Combine(Paths.DataDir, "scan.cache.xml"); } }

        public static List<AppInfo> Load()
        {
            List<AppInfo> list = new List<AppInfo>();
            try
            {
                string path = CachePath;
                if (!File.Exists(path)) return list;
                XmlDocument doc = SafeXml.Load(path);
                XmlNodeList nodes = doc.SelectNodes("/scan/app");
                if (nodes == null) return list;
                foreach (XmlNode node in nodes)
                {
                    XmlElement el = node as XmlElement;
                    if (el == null) continue;
                    AppInfo a = new AppInfo();
                    a.Name = el.GetAttribute("name");
                    a.TargetPath = el.GetAttribute("target");
                    a.ShortcutPath = el.GetAttribute("shortcut");
                    a.LinkTarget = el.GetAttribute("link");
                    a.InstallLocation = el.GetAttribute("install");
                    a.UninstallString = el.GetAttribute("uninstall");
                    a.DisplayIcon = el.GetAttribute("icon");
                    a.Category = el.GetAttribute("category");
                    a.Source = el.GetAttribute("source");
                    a.Key = el.GetAttribute("key");
                    a.IsUwp = el.GetAttribute("uwp") == "1";
                    a.IsDesktop = el.GetAttribute("desktop") == "1";
                    a.IsFile = el.GetAttribute("file") == "1";
                    a.IsFolder = el.GetAttribute("folder") == "1";
                    if (!string.IsNullOrEmpty(a.Name)) list.Add(a);
                }
            }
            catch (Exception ex) { Paths.LogError(ex); list.Clear(); }
            return list;
        }

        public static void Save(List<AppInfo> list)
        {
            if (list == null) return;
            try
            {
                string path = CachePath;
                string tmp = path + ".tmp";
                XmlWriterSettings settings = new XmlWriterSettings();
                settings.Indent = false;
                settings.Encoding = new UTF8Encoding(false);
                using (XmlWriter w = XmlWriter.Create(tmp, settings))
                {
                    w.WriteStartDocument();
                    w.WriteStartElement("scan");
                    foreach (AppInfo a in list)
                    {
                        if (a == null || string.IsNullOrEmpty(a.Name)) continue;
                        w.WriteStartElement("app");
                        WriteSafeAttribute(w, "name", a.Name);
                        if (!string.IsNullOrEmpty(a.TargetPath)) WriteSafeAttribute(w, "target", a.TargetPath);
                        if (!string.IsNullOrEmpty(a.ShortcutPath)) WriteSafeAttribute(w, "shortcut", a.ShortcutPath);
                        if (!string.IsNullOrEmpty(a.LinkTarget)) WriteSafeAttribute(w, "link", a.LinkTarget);
                        if (!string.IsNullOrEmpty(a.InstallLocation)) WriteSafeAttribute(w, "install", a.InstallLocation);
                        if (!string.IsNullOrEmpty(a.UninstallString)) WriteSafeAttribute(w, "uninstall", a.UninstallString);
                        if (!string.IsNullOrEmpty(a.DisplayIcon)) WriteSafeAttribute(w, "icon", a.DisplayIcon);
                        if (!string.IsNullOrEmpty(a.Category)) WriteSafeAttribute(w, "category", a.Category);
                        if (!string.IsNullOrEmpty(a.Source)) WriteSafeAttribute(w, "source", a.Source);
                        if (!string.IsNullOrEmpty(a.Key)) WriteSafeAttribute(w, "key", a.Key);
                        if (a.IsUwp) w.WriteAttributeString("uwp", "1");
                        if (a.IsDesktop) w.WriteAttributeString("desktop", "1");
                        if (a.IsFile) w.WriteAttributeString("file", "1");
                        if (a.IsFolder) w.WriteAttributeString("folder", "1");
                        w.WriteEndElement();
                    }
                    w.WriteEndElement();
                    w.WriteEndDocument();
                }
                if (File.Exists(path)) Paths.ReplaceFile(tmp, path);
                else File.Move(tmp, path);
            }
            catch (Exception ex) { Paths.LogError(ex); }
        }

        private static void WriteSafeAttribute(XmlWriter writer, string name, string value)
        {
            writer.WriteAttributeString(name, XmlSafe(value));
        }

        /// <summary>移除 XML 1.0 不允许的控制字符，避免一个非法字符让整份扫描缓存写入失败。</summary>
        private static string XmlSafe(string value)
        {
            if (string.IsNullOrEmpty(value)) return value ?? string.Empty;
            StringBuilder safe = null;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (XmlConvert.IsXmlChar(c))
                {
                    if (safe != null) safe.Append(c);
                    continue;
                }
                if (char.IsHighSurrogate(c) && i + 1 < value.Length
                    && XmlConvert.IsXmlSurrogatePair(c, value[i + 1]))
                {
                    if (safe != null) { safe.Append(c); safe.Append(value[i + 1]); }
                    i++;
                    continue;
                }
                if (safe == null)
                {
                    safe = new StringBuilder(value.Length);
                    safe.Append(value, 0, i);
                }
                safe.Append(' ');
            }
            return safe == null ? value : safe.ToString();
        }
    }
}
