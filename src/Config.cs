using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace AppManager
{
    internal static class SafeXml
    {
        internal const long MaxXmlBytes = 128L * 1024 * 1024;

        public static XmlDocument Load(string filePath)
        {
            FileInfo info = new FileInfo(filePath);
            if (info.Length > MaxXmlBytes)
                throw new InvalidDataException("XML 文件超过 128 MB 上限：" + filePath);
            XmlReaderSettings settings = new XmlReaderSettings();
            settings.DtdProcessing = DtdProcessing.Prohibit;
            settings.XmlResolver = null;
            settings.MaxCharactersInDocument = MaxXmlBytes;
            using (XmlReader reader = XmlReader.Create(filePath, settings))
            {
                XmlDocument doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(reader);
                return doc;
            }
        }
    }

    /// <summary>统一管理运行期路径（数据目录 / 配置 / 收纳目录 / 备份目录 / 日志）。</summary>
    internal static class Paths
    {
        public static string DataDir
        {
            get
            {
                string dir = DataDirOverride ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>自测注入的配置文件路径；非空时替代默认 config.xml，避免用例触碰真实配置。</summary>
        internal static string ConfigFileOverride;
        internal static string DataDirOverride;

        public static string ConfigFile
        {
            get { return ConfigFileOverride ?? Path.Combine(DataDir, "config.xml"); }
        }

        /// <summary>新版桌面收纳目录。</summary>
        public static string DesktopBackupDir { get { return Path.Combine(DataDir, "DesktopBackup"); } }

        /// <summary>旧版桌面收纳目录（迁移前的 DesktopStash），备份时一并快照。</summary>
        public static string LegacyStashDir { get { return Path.Combine(DataDir, "DesktopStash"); } }

        /// <summary>布局备份根目录。</summary>
        public static string BackupsDir
        {
            get
            {
                string dir = Path.Combine(DataDir, "Backups");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string LogFile { get { return Path.Combine(DataDir, "error.log"); } }

        public static string RenameLogFile { get { return Path.Combine(DataDir, "rename.log"); } }

        /// <summary>
        /// 改名意图日志：磁盘改名前先记意图，资源库保存后再记结果；进程在两者之间中断时，
        /// 最后一条「改名」行就是未完成的意图（磁盘已改、记录未迁移）。绝不抛出。
        /// </summary>
        public static void LogRenameIntent(string stage, string oldPath, string newPath)
        {
            try
            {
                // 与 error.log 同一口径：只保留最近 5MB；轮转失败也不能影响主流程。
                FileInfo log = new FileInfo(RenameLogFile);
                if (log.Exists && log.Length >= 5L * 1024 * 1024)
                {
                    string previous = RenameLogFile + ".1";
                    try { if (File.Exists(previous)) File.Delete(previous); } catch { }
                    try { File.Move(RenameLogFile, previous); } catch { }
                }
                File.AppendAllText(RenameLogFile, string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}：{2} => {3}\r\n",
                    DateTime.Now, stage, oldPath, newPath), System.Text.Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>异常写入 error.log，绝不抛出。</summary>
        public static void LogError(Exception ex)
        {
            try
            {
                // 日志只保留最近 5MB；轮转失败也不能影响主流程。
                FileInfo log = new FileInfo(LogFile);
                if (log.Exists && log.Length >= 5L * 1024 * 1024)
                {
                    string previous = LogFile + ".1";
                    try { if (File.Exists(previous)) File.Delete(previous); } catch { }
                    try { File.Move(LogFile, previous); } catch { }
                }
                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}\r\n{2}\r\n\r\n",
                    DateTime.Now, ex.Message, ex);
                File.AppendAllText(LogFile, line, System.Text.Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>
        /// 原子替换临时文件。杀毒/索引器可能短暂持有目标文件，导致 File.Replace 报“无法删除要被替换的文件”；
        /// 仅对此类 IOException 做有限退避重试，持续失败仍抛给调用方，临时文件由调用方保留处理。
        /// </summary>
        internal static void ReplaceFile(string temporary, string target)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { File.Replace(temporary, target, null); return; }
                catch (IOException)
                {
                    if (attempt >= 4) throw;
                    System.Threading.Thread.Sleep(40 * (attempt + 1));
                }
            }
        }
    }

    /// <summary>
    /// 桌面收纳备份条目：记录原路径、当前路径、是否快捷方式，用于一键还原。
    /// </summary>
    public class DesktopBackupEntry
    {
        public string OriginalPath = string.Empty;
        public string CurrentPath = string.Empty;
        public bool IsShortcut = true;
        // 收纳对象类型与处理方式：目录条目、副本模式（false=搬家移动，true=副本拷贝）
        public bool IsDir = false;
        public bool IsCopy = false;
    }

    /// <summary>
    /// 资源分类下的「集合」（相簿式分组）：仅存名称/说明/封面元数据。
    /// 成员关系复用 ItemCategories 多归属机制（键为 col:父分类/集合名），
    /// 不搬动实体文件；删除集合只解除归属，文件保留在父分类。
    /// </summary>
    public class ResourceCollection
    {
        public string Name = string.Empty;          // 集合名（同一父分类内唯一）
        public string Parent = string.Empty;       // 所属资源分类（照片/视频/…/自建资源分类）
        public string ParentCollection = string.Empty; // 直接父集合键；空 = 直接属于 Parent 分类
        public string Description = string.Empty;  // 说明（集合详情栏展示）
        public string Cover = string.Empty;        // 自定义封面图片路径；空 = 自动取首个成员缩略图
        public float CoverFocusX = 0.5F;           // 封面取景焦点横向位置（0~1，0.5 居中）
        public float CoverFocusY = 0.5F;           // 封面取景焦点纵向位置（0~1，0.5 居中）
    }

    /// <summary>集合键规则：col: 前缀避免与真实分类名冲突，形如 col:照片/旅行。</summary>
    internal static class CollectionKeys
    {
        public const string Prefix = "col:";
        public const int MaxDepth = 16;
        public const int MaxKeyLength = 2048;
        public const int MaxCollections = 10000;

        /// <summary>构造直接属于资源分类的集合键（col:父分类/集合名）。业务代码优先用 GetKey(ResourceCollection)。</summary>
        public static string Make(string parent, string name)
        {
            return Prefix + parent + "/" + name;
        }

        /// <summary>统一集合键入口：同一父节点下追加名称，嵌套集合自动继承完整父键。</summary>
        public static string GetKey(ResourceCollection collection)
        {
            if (collection == null) throw new ArgumentNullException("collection");
            return GetKey(collection.Parent, collection.ParentCollection, collection.Name);
        }

        /// <summary>按根资源分类、直接父集合键和名称构造集合键。</summary>
        public static string GetKey(string parent, string parentCollection, string name)
        {
            if (!string.IsNullOrEmpty(parentCollection)) return parentCollection + "/" + (name ?? string.Empty);
            return Make(parent, name ?? string.Empty);
        }

        /// <summary>在父节点下追加名称；父节点既可以是资源分类，也可以是完整集合键。</summary>
        public static string GetChildKey(string parentKey, string name)
        {
            if (IsCollectionKey(parentKey)) return parentKey + "/" + (name ?? string.Empty);
            return Make(parentKey, name ?? string.Empty);
        }

        /// <summary>集合完整路径的可读形式（根分类 / 父集合 / ... / 名称）。</summary>
        public static string DisplayPath(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            if (!IsCollectionKey(key)) return key;
            return key.Substring(Prefix.Length).Replace("/", " / ");
        }

        /// <summary>解析集合键；根分类、直接父集合键（根集合为空）和名称均须完整。</summary>
        public static bool TryParse(string key, out string parent, out string parentCollection, out string name)
        {
            parent = string.Empty;
            parentCollection = string.Empty;
            name = string.Empty;
            if (!IsCollectionKey(key)) return false;
            string[] parts = key.Substring(Prefix.Length).Split('/');
            if (parts.Length < 2) return false;
            for (int i = 0; i < parts.Length; i++) if (parts[i].Length == 0) return false;
            parent = parts[0];
            name = parts[parts.Length - 1];
            if (parts.Length > 2)
            {
                StringBuilder builder = new StringBuilder(Prefix + parts[0]);
                for (int i = 1; i < parts.Length - 1; i++) builder.Append('/').Append(parts[i]);
                parentCollection = builder.ToString();
            }
            return true;
        }

        /// <summary>集合在资源分类下的深度：直接成员为 1，子集合为 2。</summary>
        public static int Depth(string key)
        {
            string parent, parentCollection, name;
            if (!TryParse(key, out parent, out parentCollection, out name)) return 0;
            int depth = 1;
            while (!string.IsNullOrEmpty(parentCollection))
            {
                depth++;
                if (!TryParse(parentCollection, out parent, out parentCollection, out name)) return 0;
            }
            return depth;
        }

        /// <summary>是否严格后代：按完整键段边界比较，col:a/b 不会误判 col:a/bc 的后代。</summary>
        public static bool IsDescendantOrSelf(string ancestor, string candidate)
        {
            if (string.IsNullOrEmpty(ancestor) || string.IsNullOrEmpty(candidate)) return false;
            if (string.Equals(ancestor, candidate, StringComparison.Ordinal)) return true;
            return candidate.Length > ancestor.Length
                && candidate.StartsWith(ancestor + "/", StringComparison.Ordinal);
        }

        /// <summary>是否为集合键（用于列表「所属」列等处过滤内部标识）。</summary>
        public static bool IsCollectionKey(string key)
        {
            return key != null && key.StartsWith(Prefix, StringComparison.Ordinal);
        }

        /// <summary>解析配置中指向集合的引用键；图标配置使用 resource: 前缀，其余位置直接存集合键。</summary>
        public static bool TryGetReferencedCollectionKey(string value, out string collectionKey)
        {
            collectionKey = null;
            if (IsCollectionKey(value)) { collectionKey = value; return true; }
            const string resourcePrefix = "resource:";
            if (value != null && value.StartsWith(resourcePrefix, StringComparison.Ordinal)
                && IsCollectionKey(value.Substring(resourcePrefix.Length)))
            {
                collectionKey = value.Substring(resourcePrefix.Length);
                return true;
            }
            return false;
        }
    }

    /// <summary>集合树的只读索引：统一按键查找、枚举直接子节点和判断后代。</summary>
    internal sealed class CollectionIndex
    {
        private readonly Dictionary<string, ResourceCollection> byKey =
            new Dictionary<string, ResourceCollection>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<ResourceCollection>> byParent =
            new Dictionary<string, List<ResourceCollection>>(StringComparer.Ordinal);

        internal CollectionIndex(IEnumerable<ResourceCollection> collections)
        {
            if (collections == null) return;
            foreach (ResourceCollection collection in collections)
            {
                if (collection == null) continue;
                string key = CollectionKeys.GetKey(collection);
                if (!byKey.ContainsKey(key)) byKey[key] = collection;
                string parent = collection.ParentCollection ?? string.Empty;
                List<ResourceCollection> children;
                if (!byParent.TryGetValue(parent, out children))
                {
                    children = new List<ResourceCollection>();
                    byParent[parent] = children;
                }
                children.Add(collection);
            }
        }

        internal int Count { get { return byKey.Count; } }

        internal bool TryGet(string key, out ResourceCollection collection)
        {
            return byKey.TryGetValue(key ?? string.Empty, out collection);
        }

        internal ResourceCollection Find(string key)
        {
            ResourceCollection collection;
            return TryGet(key, out collection) ? collection : null;
        }

        /// <summary>直接子集合；parentCollectionKey 为空时返回各资源分类下的一级集合。</summary>
        internal List<ResourceCollection> Children(string parentCollectionKey)
        {
            List<ResourceCollection> children;
            return byParent.TryGetValue(parentCollectionKey ?? string.Empty, out children)
                ? new List<ResourceCollection>(children) : new List<ResourceCollection>();
        }

        internal bool IsDescendantOrSelf(string ancestorKey, string candidateKey)
        {
            return CollectionKeys.IsDescendantOrSelf(ancestorKey, candidateKey);
        }
    }

    /// <summary>集合拖动落点语义；目标父节点和同级位置由 MovePlan 统一计算。</summary>
    internal enum CollectionMoveKind
    {
        Before,
        After,
        Into,
        ToRoot
    }

    /// <summary>一次集合移动的原始请求；Before/After/Into 使用 TargetKey，ToRoot 忽略 TargetKey。</summary>
    public sealed class CollectionMoveRequest
    {
        internal string SourceKey = string.Empty;
        internal string TargetKey = string.Empty;
        internal CollectionMoveKind Kind;
    }

    /// <summary>
    /// 集合移动计划：校验阶段一次性算出目标父节点、同级插入位置和整棵子树的新键。
    /// 反馈与最终落点都重建同一计划，避免视觉接受但执行拒绝。
    /// </summary>
    internal sealed class CollectionMovePlan
    {
        internal ResourceCollection Source;
        internal List<ResourceCollection> Subtree = new List<ResourceCollection>();
        internal Dictionary<string, string> KeyMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal string SourceKey = string.Empty;
        internal string OldParentCollection = string.Empty;
        internal string NewParentCollection = string.Empty;
        internal string NewParentKey = string.Empty;
        internal string DatabaseParentKey = string.Empty;
        internal string NewRootKey = string.Empty;
        internal int InsertIndex;
        internal bool ChangesParent;
        internal bool NoOp;
    }

    /// <summary>集合的纯配置操作：查找/成员增删/重命名与删除时的归属键迁移，供 MainForm 与自测共用。</summary>
    internal static class CollectionOps
    {
        /// <summary>按父分类与名称查找集合定义；未找到返回 null。</summary>
        public static ResourceCollection Find(AppConfig cfg, string parent, string name)
        {
            return FindSibling(cfg, parent, string.Empty, name);
        }

        /// <summary>按直接父集合与名称查找同级集合；parentCollection 为空表示资源分类下的一级集合。</summary>
        public static ResourceCollection FindSibling(AppConfig cfg, string parent, string parentCollection, string name)
        {
            if (cfg == null) return null;
            for (int i = 0; i < cfg.Collections.Count; i++)
            {
                ResourceCollection c = cfg.Collections[i];
                if (c == null || !string.Equals(c.Parent, parent, StringComparison.Ordinal)
                    || !string.Equals(c.ParentCollection ?? string.Empty, parentCollection ?? string.Empty, StringComparison.Ordinal)
                    || !string.Equals(c.Name, name, StringComparison.Ordinal)) continue;
                return c;
            }
            return null;
        }

        /// <summary>按完整集合键查找定义；键必须与集合的 Parent/ParentCollection/Name 完全一致。</summary>
        public static ResourceCollection FindByKey(AppConfig cfg, string key)
        {
            if (cfg == null || string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < cfg.Collections.Count; i++)
            {
                ResourceCollection c = cfg.Collections[i];
                if (c != null && string.Equals(CollectionKeys.GetKey(c), key, StringComparison.Ordinal)) return c;
            }
            return null;
        }

        /// <summary>同一直接父节点下集合名是否已存在（一级集合口径）。</summary>
        public static bool NameExists(AppConfig cfg, string parent, string name)
        {
            return NameExists(cfg, parent, string.Empty, name);
        }

        /// <summary>同一直接父节点下集合名是否已存在；parentCollection 为空表示资源分类下的一级集合。</summary>
        public static bool NameExists(AppConfig cfg, string parent, string parentCollection, string name)
        {
            return cfg != null && SiblingNameTaken(cfg, parent, parentCollection ?? string.Empty, name, null);
        }

        /// <summary>
        /// 新建或编辑集合前的整体校验（编辑页边输入边调用，保存前再调用一次）：名称、同级重名、
        /// 不能放进自身子树、整棵子树的路径长度与层级、集合总数。editing 为 null 表示新建。
        /// 不检查目标父集合是否存在（由调用方按当前界面上下文判断）。返回给用户看的问题说明；null 表示可以保存。
        /// </summary>
        public static string ValidateDraft(AppConfig cfg, string root, string parentCollection, string name,
            ResourceCollection editing)
        {
            if (cfg == null) return "配置不可用。";
            parentCollection = parentCollection ?? string.Empty;
            name = (name ?? string.Empty).Trim();
            string error = CategoryRules.ValidateCollectionName(name);
            if (error != null) return error;

            string oldKey = editing == null ? null : CollectionKeys.GetKey(editing);
            string oldParent = editing == null ? null : editing.ParentCollection ?? string.Empty;
            if (editing != null && CollectionKeys.IsDescendantOrSelf(oldKey, parentCollection))
                return "不能把集合放进它自己或它的子集合里。";
            if (SiblingNameTaken(cfg, root, parentCollection, name, editing))
                return "这个位置已经有「" + name + "」了，请换一个名称。";
            bool moved = editing != null && !string.Equals(oldParent, parentCollection, StringComparison.Ordinal);
            bool renamed = editing != null && !string.Equals(editing.Name, name, StringComparison.Ordinal);
            // 改名和移动在同一次保存里按「先改名、再移动」落库：新名称在原位置也必须空着
            if (moved && renamed && SiblingNameTaken(cfg, root, oldParent, name, editing))
                return "原来的位置已经有「" + name + "」了：请先只改位置并保存，再改名称。";

            string newKey = CollectionKeys.GetKey(root, parentCollection, name);
            if (editing == null)
            {
                error = KeyLimitError(newKey);
                if (error != null) return error;
                int count = 0;
                for (int i = 0; i < cfg.Collections.Count; i++) if (cfg.Collections[i] != null) count++;
                if (count >= CollectionKeys.MaxCollections)
                    return "集合数量超过上限（最多 " + CollectionKeys.MaxCollections + " 个）。";
                return null;
            }
            if (!moved && !renamed) return null;
            List<ResourceCollection> subtree = Subtree(cfg, editing);
            for (int i = 0; i < subtree.Count; i++)
            {
                error = KeyLimitError(newKey + CollectionKeys.GetKey(subtree[i]).Substring(oldKey.Length));
                if (error != null) return error;
            }
            return null;
        }

        private static string KeyLimitError(string key)
        {
            if (key.Length > CollectionKeys.MaxKeyLength)
                return "集合路径过长（最多 " + CollectionKeys.MaxKeyLength + " 个字符）。";
            int depth = CollectionKeys.Depth(key);
            if (depth <= 0 || depth > CollectionKeys.MaxDepth)
                return "集合嵌套层级超过上限（最多 " + CollectionKeys.MaxDepth + " 层）。";
            return null;
        }

        /// <summary>同一直接父节点下是否已有同名集合（不区分大小写）；exclude 是正在编辑的集合自身。</summary>
        private static bool SiblingNameTaken(AppConfig cfg, string root, string parentCollection, string name,
            ResourceCollection exclude)
        {
            for (int i = 0; i < cfg.Collections.Count; i++)
            {
                ResourceCollection c = cfg.Collections[i];
                if (c == null || ReferenceEquals(c, exclude)
                    || !string.Equals(c.Parent, root, StringComparison.Ordinal)
                    || !string.Equals(c.ParentCollection ?? string.Empty, parentCollection, StringComparison.Ordinal)
                    || !string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                return true;
            }
            return false;
        }

        /// <summary>返回集合自身及其全部后代；键按完整段边界判断。</summary>
        public static List<ResourceCollection> Subtree(AppConfig cfg, ResourceCollection collection)
        {
            List<ResourceCollection> result = new List<ResourceCollection>();
            if (cfg == null || collection == null) return result;
            string rootKey = CollectionKeys.GetKey(collection);
            for (int i = 0; i < cfg.Collections.Count; i++)
            {
                ResourceCollection c = cfg.Collections[i];
                if (c != null && CollectionKeys.IsDescendantOrSelf(rootKey, CollectionKeys.GetKey(c)))
                    result.Add(c);
            }
            return result;
        }

        /// <summary>
        /// 构建集合移动计划。InsertIndex 的口径是“目标同级列表移除源节点后的插入索引”；
        /// 同父且位置不变、拖到自身、拖入当前父节点和一级集合拖到「全部」均返回 NoOp。
        /// </summary>
        public static bool TryBuildMovePlan(AppConfig cfg, CollectionMoveRequest request,
            out CollectionMovePlan plan, out string error)
        {
            plan = null;
            error = null;
            if (cfg == null) { error = "配置不可用。"; return false; }
            if (request == null) { error = "移动请求为空。"; return false; }

            ResourceCollection source = FindByKey(cfg, request.SourceKey);
            if (source == null) { error = "源集合已不存在。"; return false; }
            string sourceKey = CollectionKeys.GetKey(source);
            string oldParent = source.ParentCollection ?? string.Empty;
            string newParent;
            int insertIndex;

            if (request.Kind == CollectionMoveKind.ToRoot)
            {
                newParent = string.Empty;
                if (string.IsNullOrEmpty(oldParent))
                    return CompleteNoOp(source, sourceKey, oldParent, out plan);
                insertIndex = ChildrenOf(cfg, source.Parent, newParent, source).Count;
            }
            else
            {
                ResourceCollection target = FindByKey(cfg, request.TargetKey);
                if (target == null) { error = "目标集合已不存在。"; return false; }
                if (target == source) return CompleteNoOp(source, sourceKey, oldParent, out plan);
                if (!string.Equals(target.Parent, source.Parent, StringComparison.Ordinal))
                {
                    error = "集合不能移动到其他资源分类。";
                    return false;
                }
                string targetKey = CollectionKeys.GetKey(target);
                if (CollectionKeys.IsDescendantOrSelf(sourceKey, targetKey))
                {
                    error = "集合不能移动到自身或子集合中。";
                    return false;
                }

                if (request.Kind == CollectionMoveKind.Into)
                {
                    newParent = targetKey;
                    if (string.Equals(oldParent, newParent, StringComparison.Ordinal))
                        return CompleteNoOp(source, sourceKey, oldParent, out plan);
                    insertIndex = ChildrenOf(cfg, source.Parent, newParent, source).Count;
                }
                else if (request.Kind == CollectionMoveKind.Before
                    || request.Kind == CollectionMoveKind.After)
                {
                    newParent = target.ParentCollection ?? string.Empty;
                    List<ResourceCollection> siblings = ChildrenOf(cfg, source.Parent, newParent, source);
                    int targetIndex = ReferenceIndex(siblings, target);
                    if (targetIndex < 0)
                    {
                        error = "目标集合不在其父集合的同级列表中。";
                        return false;
                    }
                    insertIndex = request.Kind == CollectionMoveKind.Before ? targetIndex : targetIndex + 1;
                }
                else
                {
                    error = "未知的集合移动方式。";
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(newParent))
            {
                ResourceCollection parent = FindByKey(cfg, newParent);
                if (parent == null) { error = "目标父集合已不存在。"; return false; }
                if (!string.Equals(parent.Parent, source.Parent, StringComparison.Ordinal))
                {
                    error = "目标父集合不属于当前资源分类。";
                    return false;
                }
                if (CollectionKeys.IsDescendantOrSelf(sourceKey, newParent))
                {
                    error = "集合不能移动到自身或子集合中。";
                    return false;
                }
            }

            bool changesParent = !string.Equals(oldParent, newParent, StringComparison.Ordinal);
            if (!changesParent)
            {
                int currentIndex = SiblingIndex(cfg, source);
                if (currentIndex >= 0 && insertIndex == currentIndex)
                    return CompleteNoOp(source, sourceKey, oldParent, out plan);
            }

            List<ResourceCollection> targetSiblings = ChildrenOf(cfg, source.Parent, newParent, source);
            if (insertIndex < 0 || insertIndex > targetSiblings.Count)
            {
                error = "集合目标位置无效。";
                return false;
            }
            for (int i = 0; i < targetSiblings.Count; i++)
            {
                ResourceCollection sibling = targetSiblings[i];
                if (sibling != null && string.Equals(sibling.Name, source.Name, StringComparison.OrdinalIgnoreCase))
                {
                    error = "目标位置已存在同名集合「" + source.Name + "」。";
                    return false;
                }
            }

            List<ResourceCollection> subtree = Subtree(cfg, source);
            if (subtree.Count == 0 || !subtree.Contains(source))
            {
                error = "集合定义不在当前配置中。";
                return false;
            }

            string newRootKey = sourceKey;
            Dictionary<string, string> keyMap = new Dictionary<string, string>(StringComparer.Ordinal);
            if (changesParent)
            {
                newRootKey = string.IsNullOrEmpty(newParent)
                    ? CollectionKeys.Make(source.Parent, source.Name)
                    : CollectionKeys.GetChildKey(newParent, source.Name);
                HashSet<ResourceCollection> subtreeSet = new HashSet<ResourceCollection>(subtree);
                HashSet<string> externalKeys = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < cfg.Collections.Count; i++)
                {
                    ResourceCollection other = cfg.Collections[i];
                    if (other == null || subtreeSet.Contains(other)) continue;
                    externalKeys.Add(CollectionKeys.GetKey(other));
                }

                HashSet<string> targets = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < subtree.Count; i++)
                {
                    ResourceCollection c = subtree[i];
                    string oldKey = CollectionKeys.GetKey(c);
                    string newKey = newRootKey + oldKey.Substring(sourceKey.Length);
                    if (newKey.Length > CollectionKeys.MaxKeyLength)
                    {
                        error = "集合路径过长（最多 " + CollectionKeys.MaxKeyLength + " 个字符）：" + newKey;
                        return false;
                    }
                    int depth = CollectionKeys.Depth(newKey);
                    if (depth <= 0 || depth > CollectionKeys.MaxDepth)
                    {
                        error = "集合嵌套层级超过上限（最多 " + CollectionKeys.MaxDepth + " 层）：" + newKey;
                        return false;
                    }
                    if (externalKeys.Contains(newKey))
                    {
                        error = "目标路径已存在集合：" + newKey;
                        return false;
                    }
                    if (!targets.Add(newKey))
                    {
                        error = "集合移动产生了重复路径：" + newKey;
                        return false;
                    }
                    keyMap[oldKey] = newKey;
                }
            }

            plan = new CollectionMovePlan();
            plan.Source = source;
            plan.Subtree = subtree;
            plan.KeyMap = keyMap;
            plan.SourceKey = sourceKey;
            plan.OldParentCollection = oldParent;
            plan.NewParentCollection = newParent;
            plan.NewParentKey = newParent;
            plan.DatabaseParentKey = string.IsNullOrEmpty(newParent) ? source.Parent : newParent;
            plan.NewRootKey = newRootKey;
            plan.InsertIndex = insertIndex;
            plan.ChangesParent = changesParent;
            plan.NoOp = false;
            return true;
        }

        private static bool CompleteNoOp(ResourceCollection source, string sourceKey, string oldParent,
            out CollectionMovePlan plan)
        {
            plan = new CollectionMovePlan();
            plan.Source = source;
            plan.SourceKey = sourceKey;
            plan.OldParentCollection = oldParent;
            plan.NewParentCollection = oldParent;
            plan.NewParentKey = oldParent;
            plan.DatabaseParentKey = source.Parent;
            plan.NewRootKey = sourceKey;
            plan.ChangesParent = false;
            plan.NoOp = true;
            return true;
        }

        /// <summary>应用已校验的移动计划；改父时先迁移整棵子树键，再调整同级顺序。</summary>
        public static void ApplyMovePlan(AppConfig cfg, CollectionMovePlan plan)
        {
            if (cfg == null) throw new ArgumentNullException("cfg");
            if (plan == null) throw new ArgumentNullException("plan");
            if (plan.NoOp) return;
            ResourceCollection source = plan.Source;
            if (source == null || !cfg.Collections.Contains(source))
                throw new InvalidOperationException("集合定义不在当前配置中。");

            if (plan.ChangesParent)
            {
                for (int i = 0; i < cfg.Collections.Count; i++)
                {
                    ResourceCollection c = cfg.Collections[i];
                    if (c == null || string.IsNullOrEmpty(c.ParentCollection)) continue;
                    string mapped;
                    if (plan.KeyMap.TryGetValue(c.ParentCollection, out mapped)) c.ParentCollection = mapped;
                }
                source.ParentCollection = plan.NewParentCollection ?? string.Empty;
                RemapCollectionReferences(cfg, plan.KeyMap);
            }
            MoveInCollections(cfg, source, plan.NewParentCollection ?? string.Empty, plan.InsertIndex);
            if (plan.ChangesParent)
                cfg.QueueCollectionMove(plan.SourceKey, plan.NewRootKey, plan.DatabaseParentKey);
        }

        private static List<ResourceCollection> ChildrenOf(AppConfig cfg, string parentCategory,
            string parentCollection, ResourceCollection exclude)
        {
            List<ResourceCollection> result = new List<ResourceCollection>();
            if (cfg == null || cfg.Collections == null) return result;
            parentCollection = parentCollection ?? string.Empty;
            for (int i = 0; i < cfg.Collections.Count; i++)
            {
                ResourceCollection c = cfg.Collections[i];
                if (c == null || ReferenceEquals(c, exclude)) continue;
                if (!string.Equals(c.Parent, parentCategory, StringComparison.Ordinal)
                    || !string.Equals(c.ParentCollection ?? string.Empty, parentCollection, StringComparison.Ordinal))
                    continue;
                result.Add(c);
            }
            return result;
        }

        private static int SiblingIndex(AppConfig cfg, ResourceCollection collection)
        {
            if (cfg == null || collection == null) return -1;
            int sourceIndex = cfg.Collections.IndexOf(collection);
            if (sourceIndex < 0) return -1;
            string parentCollection = collection.ParentCollection ?? string.Empty;
            int index = 0;
            for (int i = 0; i < sourceIndex; i++)
            {
                ResourceCollection c = cfg.Collections[i];
                if (c != null && string.Equals(c.Parent, collection.Parent, StringComparison.Ordinal)
                    && string.Equals(c.ParentCollection ?? string.Empty, parentCollection, StringComparison.Ordinal))
                    index++;
            }
            return index;
        }

        private static int ReferenceIndex(List<ResourceCollection> collections, ResourceCollection target)
        {
            if (collections == null || target == null) return -1;
            for (int i = 0; i < collections.Count; i++)
                if (ReferenceEquals(collections[i], target)) return i;
            return -1;
        }

        private static void MoveInCollections(AppConfig cfg, ResourceCollection source,
            string newParentCollection, int insertIndex)
        {
            int sourceIndex = cfg.Collections.IndexOf(source);
            if (sourceIndex < 0) throw new InvalidOperationException("集合定义不在当前配置中。");
            cfg.Collections.RemoveAt(sourceIndex);
            List<ResourceCollection> siblings = ChildrenOf(cfg, source.Parent, newParentCollection, null);
            if (insertIndex < 0) insertIndex = 0;
            if (insertIndex > siblings.Count) insertIndex = siblings.Count;

            int targetIndex;
            if (insertIndex < siblings.Count)
            {
                targetIndex = cfg.Collections.IndexOf(siblings[insertIndex]);
            }
            else if (siblings.Count > 0)
            {
                targetIndex = cfg.Collections.IndexOf(siblings[siblings.Count - 1]) + 1;
            }
            else if (!string.IsNullOrEmpty(newParentCollection))
            {
                ResourceCollection parent = FindByKey(cfg, newParentCollection);
                targetIndex = parent == null ? cfg.Collections.Count : cfg.Collections.IndexOf(parent) + 1;
            }
            else
            {
                targetIndex = cfg.Collections.Count;
            }
            if (targetIndex < 0 || targetIndex > cfg.Collections.Count)
                throw new InvalidOperationException("集合目标位置无效。");
            cfg.Collections.Insert(targetIndex, source);
        }

        /// <summary>统计会被这些集合移除归属的条目数；只算额外归属，不改条目所在分类。</summary>
        public static int CountAffectedMembers(AppConfig cfg, IEnumerable<ResourceCollection> collections)
        {
            if (cfg == null || collections == null) return 0;
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (ResourceCollection c in collections) if (c != null) keys.Add(CollectionKeys.GetKey(c));
            if (keys.Count == 0) return 0;
            int count = 0;
            foreach (KeyValuePair<string, List<string>> entry in cfg.ItemCategories)
            {
                if (entry.Value == null) continue;
                for (int i = 0; i < entry.Value.Count; i++)
                    if (keys.Contains(entry.Value[i])) { count++; break; }
            }
            return count;
        }

        /// <summary>重命名集合子树：先校验全部目标键，再一次性迁移定义、父集合引用和配置引用。</summary>
        public static Dictionary<string, string> RenameSubtree(AppConfig cfg, ResourceCollection collection, string newName)
        {
            if (cfg == null) throw new ArgumentNullException("cfg");
            if (collection == null) throw new ArgumentNullException("collection");
            string normalized = (newName ?? string.Empty).Trim();
            string nameError = CategoryRules.ValidateCollectionName(normalized);
            if (nameError != null) throw new InvalidOperationException(nameError);

            string oldRoot = CollectionKeys.GetKey(collection);
            string newRoot = CollectionKeys.GetKey(collection.Parent, collection.ParentCollection, normalized);
            List<ResourceCollection> subtree = Subtree(cfg, collection);
            if (subtree.Count == 0 || !subtree.Contains(collection))
                throw new InvalidOperationException("集合定义不在当前配置中。");

            HashSet<ResourceCollection> subtreeSet = new HashSet<ResourceCollection>(subtree);
            HashSet<string> externalKeys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < cfg.Collections.Count; i++)
            {
                ResourceCollection other = cfg.Collections[i];
                if (other == null || subtreeSet.Contains(other)) continue;
                externalKeys.Add(CollectionKeys.GetKey(other));
            }

            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            HashSet<string> targets = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < subtree.Count; i++)
            {
                ResourceCollection c = subtree[i];
                string oldKey = CollectionKeys.GetKey(c);
                string newKey = newRoot + oldKey.Substring(oldRoot.Length);
                if (newKey.Length > CollectionKeys.MaxKeyLength)
                    throw new InvalidOperationException("集合路径过长（最多 " + CollectionKeys.MaxKeyLength + " 个字符）：" + newKey);
                if (externalKeys.Contains(newKey))
                    throw new InvalidOperationException("目标路径已存在集合：" + newKey);
                if (!targets.Add(newKey))
                    throw new InvalidOperationException("集合重命名产生了重复路径：" + newKey);
                map[oldKey] = newKey;
            }

            for (int i = 0; i < cfg.Collections.Count; i++)
            {
                ResourceCollection c = cfg.Collections[i];
                if (c == null || string.IsNullOrEmpty(c.ParentCollection)) continue;
                string mapped;
                if (map.TryGetValue(c.ParentCollection, out mapped)) c.ParentCollection = mapped;
            }
            collection.Name = normalized;
            RemapCollectionReferences(cfg, map);
            return map;
        }

        /// <summary>删除集合子树定义，并一次性清理所有配置引用；不触碰真实文件或条目所在分类。</summary>
        public static List<ResourceCollection> RemoveSubtree(AppConfig cfg, ResourceCollection collection)
        {
            List<ResourceCollection> removed = Subtree(cfg, collection);
            if (removed.Count == 0) return removed;
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < removed.Count; i++) keys.Add(CollectionKeys.GetKey(removed[i]));
            cfg.Collections.RemoveAll(delegate(ResourceCollection c)
            {
                return c == null || keys.Contains(CollectionKeys.GetKey(c));
            });
            RemoveCollectionKeys(cfg, keys);
            return removed;
        }

        /// <summary>迁移配置中可能保存集合键的字段，供改名和父分类改名共用。</summary>
        private static void RemapCollectionReferences(AppConfig cfg, Dictionary<string, string> map)
        {
            if (map.Count == 0) return;
            List<string> emptyItems = new List<string>();
            foreach (KeyValuePair<string, List<string>> entry in cfg.ItemCategories)
            {
                RemapMembershipList(entry.Value, map);
                if (entry.Value == null || entry.Value.Count == 0) emptyItems.Add(entry.Key);
            }
            for (int i = 0; i < emptyItems.Count; i++) cfg.ItemCategories.Remove(emptyItems[i]);

            emptyItems.Clear();
            foreach (KeyValuePair<string, List<string>> entry in cfg.ExcludedCategories)
            {
                RemapMembershipList(entry.Value, map);
                if (entry.Value == null || entry.Value.Count == 0) emptyItems.Add(entry.Key);
            }
            for (int i = 0; i < emptyItems.Count; i++) cfg.ExcludedCategories.Remove(emptyItems[i]);

            RemapOrderKeys(cfg.ItemOrder, map);
            RemapBooleanKeys(cfg.CategoryViewMode, map);
            RemapIconKeys(cfg.CategoryIconNames, map);
            for (int i = 0; i < cfg.SidebarOrder.Count; i++)
            {
                string mapped;
                if (map.TryGetValue(cfg.SidebarOrder[i], out mapped)) cfg.SidebarOrder[i] = mapped;
            }
        }

        private static void RemapMembershipList(List<string> values, Dictionary<string, string> map)
        {
            if (values == null || values.Count == 0) return;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            int write = 0;
            for (int read = 0; read < values.Count; read++)
            {
                string value = values[read];
                string mapped;
                if (map.TryGetValue(value, out mapped)) value = mapped;
                if (seen.Add(value)) values[write++] = value;
            }
            if (write < values.Count) values.RemoveRange(write, values.Count - write);
        }

        private static void RemapOrderKeys(Dictionary<string, List<string>> values, Dictionary<string, string> map)
        {
            List<KeyValuePair<string, string>> moves = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, List<string>> entry in values)
            {
                string mapped;
                if (map.TryGetValue(entry.Key, out mapped) && !string.Equals(entry.Key, mapped, StringComparison.Ordinal))
                    moves.Add(new KeyValuePair<string, string>(entry.Key, mapped));
            }
            for (int i = 0; i < moves.Count; i++)
            {
                string oldKey = moves[i].Key, newKey = moves[i].Value;
                List<string> source;
                if (!values.TryGetValue(oldKey, out source)) continue;
                List<string> target;
                if (values.TryGetValue(newKey, out target))
                {
                    for (int j = 0; j < source.Count; j++) if (!target.Contains(source[j])) target.Add(source[j]);
                }
                else values[newKey] = new List<string>(source);
                values.Remove(oldKey);
            }
        }

        private static void RemapBooleanKeys(Dictionary<string, bool> values, Dictionary<string, string> map)
        {
            List<KeyValuePair<string, string>> moves = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, bool> entry in values)
            {
                string mapped;
                if (map.TryGetValue(entry.Key, out mapped) && !string.Equals(entry.Key, mapped, StringComparison.Ordinal))
                    moves.Add(new KeyValuePair<string, string>(entry.Key, mapped));
            }
            for (int i = 0; i < moves.Count; i++)
            {
                bool value;
                if (!values.TryGetValue(moves[i].Key, out value)) continue;
                values[moves[i].Value] = value;
                values.Remove(moves[i].Key);
            }
        }

        private static void RemapIconKeys(Dictionary<string, string> values, Dictionary<string, string> map)
        {
            List<KeyValuePair<string, string>> moves = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string> entry in values)
            {
                string collectionKey;
                if (!CollectionKeys.TryGetReferencedCollectionKey(entry.Key, out collectionKey)) continue;
                string mapped;
                if (!map.TryGetValue(collectionKey, out mapped) || string.Equals(collectionKey, mapped, StringComparison.Ordinal)) continue;
                string newKey = entry.Key.Substring(0, entry.Key.Length - collectionKey.Length) + mapped;
                moves.Add(new KeyValuePair<string, string>(entry.Key, newKey));
            }
            for (int i = 0; i < moves.Count; i++)
            {
                string value;
                if (!values.TryGetValue(moves[i].Key, out value)) continue;
                values[moves[i].Value] = value;
                values.Remove(moves[i].Key);
            }
        }

        private static void RemoveCollectionKeys(AppConfig cfg, HashSet<string> keys)
        {
            if (keys.Count == 0) return;
            List<string> emptyItems = new List<string>();
            foreach (KeyValuePair<string, List<string>> entry in cfg.ItemCategories)
            {
                if (entry.Value == null) { emptyItems.Add(entry.Key); continue; }
                entry.Value.RemoveAll(delegate(string value) { return keys.Contains(value); });
                if (entry.Value.Count == 0) emptyItems.Add(entry.Key);
            }
            for (int i = 0; i < emptyItems.Count; i++) cfg.ItemCategories.Remove(emptyItems[i]);

            emptyItems.Clear();
            foreach (KeyValuePair<string, List<string>> entry in cfg.ExcludedCategories)
            {
                if (entry.Value == null) { emptyItems.Add(entry.Key); continue; }
                entry.Value.RemoveAll(delegate(string value) { return keys.Contains(value); });
                if (entry.Value.Count == 0) emptyItems.Add(entry.Key);
            }
            for (int i = 0; i < emptyItems.Count; i++) cfg.ExcludedCategories.Remove(emptyItems[i]);

            foreach (string key in new List<string>(cfg.ItemOrder.Keys))
                if (keys.Contains(key)) cfg.ItemOrder.Remove(key);
            foreach (string key in new List<string>(cfg.CategoryViewMode.Keys))
                if (keys.Contains(key)) cfg.CategoryViewMode.Remove(key);
            foreach (string key in new List<string>(cfg.CategoryIconNames.Keys))
            {
                string collectionKey;
                if (CollectionKeys.TryGetReferencedCollectionKey(key, out collectionKey) && keys.Contains(collectionKey))
                    cfg.CategoryIconNames.Remove(key);
            }
            for (int i = cfg.SidebarOrder.Count - 1; i >= 0; i--)
                if (keys.Contains(cfg.SidebarOrder[i])) cfg.SidebarOrder.RemoveAt(i);
        }

        /// <summary>把条目键加入集合（多归属，不搬文件）；已存在不重复添加。返回是否产生变化（供调用方决定是否落盘/刷新）。</summary>
        public static bool AddMember(AppConfig cfg, string itemKey, string collectionKey)
        {
            if (string.IsNullOrEmpty(itemKey) || string.IsNullOrEmpty(collectionKey)) return false;
            List<string> cats;
            if (!cfg.ItemCategories.TryGetValue(itemKey, out cats))
            {
                cats = new List<string>();
                cfg.ItemCategories[itemKey] = cats;
            }
            if (cats.Contains(collectionKey)) return false;
            cats.Add(collectionKey);
            return true;
        }

        /// <summary>把条目键移出集合；无变化返回 false。</summary>
        public static bool RemoveMember(AppConfig cfg, string itemKey, string collectionKey)
        {
            if (string.IsNullOrEmpty(itemKey)) return false;
            List<string> cats;
            if (!cfg.ItemCategories.TryGetValue(itemKey, out cats) || !cats.Remove(collectionKey)) return false;
            if (cats.Count == 0) cfg.ItemCategories.Remove(itemKey);
            return true;
        }

        /// <summary>集合重命名：把全部条目归属中的旧集合键替换为新键。</summary>
        public static void RenameMemberKey(AppConfig cfg, string oldKey, string newKey)
        {
            foreach (KeyValuePair<string, List<string>> kv in cfg.ItemCategories)
            {
                int idx = kv.Value.IndexOf(oldKey);
                if (idx >= 0) kv.Value[idx] = newKey;
            }
        }

        /// <summary>删除集合：清除全部条目归属中的该集合键（条目本身不受影响）。</summary>
        public static void RemoveCollectionKey(AppConfig cfg, string collectionKey)
        {
            List<string> keysToRemove = new List<string>();
            foreach (KeyValuePair<string, List<string>> kv in cfg.ItemCategories)
            {
                kv.Value.Remove(collectionKey);
                if (kv.Value.Count == 0) keysToRemove.Add(kv.Key);
            }
            for (int i = 0; i < keysToRemove.Count; i++) cfg.ItemCategories.Remove(keysToRemove[i]);
        }

        /// <summary>
        /// 资源分类改名：该分类下全部集合的父分类与成员归属键同步迁移，
        /// 集合定义本身保留（否则改名后集合既进不去、成员计数也归零）。
        /// </summary>
        public static void RenameParent(AppConfig cfg, string oldParent, string newParent)
        {
            if (cfg == null) return;
            string oldBase = CollectionKeys.Prefix + (oldParent ?? string.Empty);
            string newBase = CollectionKeys.Prefix + (newParent ?? string.Empty);
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < cfg.Collections.Count; i++)
            {
                ResourceCollection c = cfg.Collections[i];
                if (c.Parent != oldParent) continue;
                string oldKey = CollectionKeys.GetKey(c);
                string newKey = newBase + oldKey.Substring(oldBase.Length);
                if (newKey.Length > CollectionKeys.MaxKeyLength)
                    throw new InvalidOperationException("集合路径过长（最多 " + CollectionKeys.MaxKeyLength + " 个字符）：" + newKey);
                map[oldKey] = newKey;
            }
            foreach (ResourceCollection c in cfg.Collections) if (c.Parent == oldParent) c.Parent = newParent;
            foreach (ResourceCollection c in cfg.Collections)
            {
                if (string.IsNullOrEmpty(c.ParentCollection)) continue;
                string mapped;
                if (map.TryGetValue(c.ParentCollection, out mapped)) c.ParentCollection = mapped;
            }
            RemapCollectionReferences(cfg, map);
        }

        /// <summary>资源分类删除：移除其下全部集合定义，并清理条目归属中的成员键。</summary>
        public static void RemoveByParent(AppConfig cfg, string parent)
        {
            if (cfg == null) return;
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < cfg.Collections.Count; i++)
                if (cfg.Collections[i].Parent == parent) keys.Add(CollectionKeys.GetKey(cfg.Collections[i]));
            cfg.Collections.RemoveAll(delegate(ResourceCollection c) { return c.Parent == parent; });
            RemoveCollectionKeys(cfg, keys);
        }
    }

    /// <summary>
    /// 用户手动添加的条目：记录路径、归属分类、是否为文件夹，
    /// 以及可选的显示名（改名）。用于分类/自定义/快捷中心下增删。
    /// </summary>
    public class AddedEntry
    {
        private string path = string.Empty, category = string.Empty, name = string.Empty, originPath = string.Empty;
        private bool folder, resource;
        internal long RecordId, ItemId;
        internal Action<AddedEntry> Changed;
        public string Path { get { return path; } set { if (path != value) { path = value ?? ""; Notify(); } } }
        public string Category { get { return category; } set { if (category != value) { category = value ?? ""; Notify(); } } }
        public string Name { get { return name; } set { if (name != value) { name = value ?? ""; Notify(); } } }
        public string OriginPath { get { return originPath; } set { if (originPath != value) { originPath = value ?? ""; Notify(); } } }
        public bool IsFolder { get { return folder; } set { if (folder != value) { folder = value; Notify(); } } }
        public bool IsResource { get { return resource; } set { if (resource != value) { resource = value; Notify(); } } }
        private void Notify() { if (Changed != null) Changed(this); }
    }

    /// <summary>
    /// 配置持久化：收藏置顶、隐藏项、自定义分类、开关、用户添加条目、桌面收纳备份清单。
    /// 采用 XML 单文件存储，读取容错（缺失字段回退默认值），异常仅写日志不抛出。
    /// </summary>
    public class AppConfig
    {
        internal const int BackupFormatVersion = 2;
        public const int DefaultDatabasePageSize = 30;
        internal static readonly int[] DatabasePageSizeOptions = { 30, 50, 100, 200 };
        private readonly object saveLock = new object();
        internal ConfigDatabase Database;
        internal string DatabaseError;
        internal long DatabaseRevision;
        internal event Action<string> SaveFailed;

        internal void QueueCategoryRename(string oldName, string newName)
        {
            if (Database != null) Database.QueueRename(oldName, newName);
        }
        internal void QueueCollectionMove(string oldKey, string newKey, string newParentKey)
        {
            if (Database != null) Database.QueueCollectionMove(oldKey, newKey, newParentKey);
        }
        internal void QueueEntryRename(string oldKey, string newKey)
        {
            if (Database != null) Database.QueueEntryRename(oldKey, newKey);
            for (int i = 0; i < Favorites.Count; i++) if (Favorites[i] == oldKey) Favorites[i] = newKey;
            for (int i = 0; i < Hidden.Count; i++) if (Hidden[i] == oldKey) Hidden[i] = newKey;
            foreach (List<string> order in ItemOrder.Values)
                for (int i = 0; i < order.Count; i++) if (order[i] == oldKey) order[i] = newKey;
        }

        /// <summary>读取失败标志：配置文件损坏/被占用时为真；本次会话禁止覆盖保存，避免默认配置回写冲掉用户数据。</summary>
        internal bool LoadFailed;

        // 开关：视图模式 + 显示隐藏 + 启动扫描
        public bool ViewGrid = true;
        public bool ShowHidden = false;
        public bool AutoScan = true;
        public bool AutoOrganizeDesktop = false;
        // 主列表每页条目数：只接受 30/50/100/200，旧配置缺省为 30；网格和列表视图共用。
        public int DatabasePageSize = DefaultDatabasePageSize;
        // 关闭主窗口行为：false=彻底退出（默认），true=关闭时隐藏到系统托盘
        public bool CloseToTray = false;

        internal static int NormalizeDatabasePageSize(int value)
        {
            for (int i = 0; i < DatabasePageSizeOptions.Length; i++)
                if (DatabasePageSizeOptions[i] == value) return value;
            return DefaultDatabasePageSize;
        }

        public List<string> Favorites = new List<string>();
        public List<string> Hidden = new List<string>();
        public List<string> CustomCategories = new List<string>();
        // 资源模式自定义分类（照片/视频/音乐等内置分类之外用户自建）
        public List<string> ResourceCategories = new List<string>();
        // 资源分类下的「集合」定义（成员关系在 ItemCategories，键前缀 col:）
        public List<ResourceCollection> Collections = new List<ResourceCollection>();
        public Dictionary<string, string> CategoryOverride = new Dictionary<string, string>();
        public AddedEntryList AddedItems = new AddedEntryList();
        public List<DesktopBackupEntry> DesktopBackup = new List<DesktopBackupEntry>();

        // 每分类独立视图模式：分类名 -> true(网格)/false(列表)，缺失则用 ViewGrid 兜底
        public Dictionary<string, bool> CategoryViewMode = new Dictionary<string, bool>();
        public Dictionary<string, string> CategoryIconNames = new Dictionary<string, string>();
        // 管理根路径：文件夹/文件搬入时的目标根目录（默认 H:\Manage，不可用时回退本地收纳目录）
        public string ManageRootPath = string.Empty;
        // 旧版软件页面的文件/文件夹存储位置（留空时按 ManageRootPath 与 ManageRootPath\Files 兜底）。
        // 界面不再提供修改，只用于启动时把其中的资源条目整理进资源存储位置，以及识别留在原处的旧条目。
        public string FolderStorePath = string.Empty;
        public string FileStorePath = string.Empty;
        // 资源模式本地文件的存储根目录（留空时按 ManageRootPath\Resources 兜底；各分类在其下建子目录）
        public string ResourceStorePath = string.Empty;
        // 资源存储位置池；顺序即优先顺序。ResourceStorePath 继续保存第一个启用位置，供旧版本读取。
        public List<ResourceStoreLocation> ResourceStoreLocations = new List<ResourceStoreLocation>();

        // 拖动排序持久化：分类名 -> 有序稳定键列表（AppInfo.Key），各分类独立
        public Dictionary<string, List<string>> ItemOrder = new Dictionary<string, List<string>>();
        // 额外归属分类（拖放「加入分类」）：条目 Key -> 额外加入的分类名集合；原分类与存储位置均不变
        public Dictionary<string, List<string>> ItemCategories = new Dictionary<string, List<string>>();
        // 从分类移除的条目：独立于隐藏开关，防止扫描时又按默认规则归回原分类
        public Dictionary<string, List<string>> ExcludedCategories = new Dictionary<string, List<string>>();
        // 侧栏中间区块分类顺序（内置分类 + 自定义分类名）；与默认顺序不一致时按此渲染并自愈回写
        public List<string> SidebarOrder = new List<string>();
        // 桌面整理模式：true=副本（保留原件），false=搬家（移动，默认）
        public bool OrganizeCopy = false;
        // 桌面整理范围：快捷方式 / 文件 / 文件夹（默认全选）
        public bool OrganizeShortcut = true;
        public bool OrganizeFile = true;
        public bool OrganizeDir = true;

        // ===== 旧版 config.xml（<appmanager> 属性式）导入标记 =====
        // 旧版以「名称归一化 id」标识条目，导入时统一写成 af:<id>，扫描时再按名称回退匹配。
        internal bool LoadedLegacy;

        private static string Dir { get { return Paths.DataDir; } }
        private static string FilePath { get { return Paths.ConfigFile; } }

        /// <summary>加载配置；文件不存在或损坏时返回默认实例，绝不抛出。</summary>
        public static AppConfig Load()
        {
            return ConfigDatabase.Load(FilePath);
        }

        /// <summary>从指定文件加载配置；文件不存在或损坏时返回默认实例，绝不抛出。</summary>
        public static AppConfig LoadFrom(string filePath)
        {
            AppConfig cfg = new AppConfig();
            try
            {
                if (!File.Exists(filePath)) return cfg;
                XmlDocument doc = SafeXml.Load(filePath);
                AppConfig loaded = ReadDocument(doc);
                if (loaded.LoadedLegacy) BackupLegacyFile(filePath);
                return loaded;
            }
            catch (Exception ex)
            {
                cfg.LoadFailed = true;
                cfg.DatabaseError = ex.Message;
                Paths.LogError(ex);
                return cfg;
            }
        }

        internal static AppConfig ReadDocument(XmlDocument doc)
        {
            AppConfig cfg = new AppConfig();
            try
            {
                XmlNode root = doc.DocumentElement;
                if (root == null) throw new InvalidDataException("配置内容为空。");
                if (root.Name != "AppManagerConfig" && !string.Equals(root.Name, "appmanager", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("配置格式不兼容。");

                // 旧版配置（<appmanager version="1">，属性式）：导入到新版模型，避免升级后分类/收藏丢失
                if (string.Equals(root.Name, "appmanager", StringComparison.OrdinalIgnoreCase))
                {
                    LoadLegacy(root, cfg);
                    cfg.LoadedLegacy = true;

                    return cfg;
                }

                int backupFormatVersion = 1;
                string versionText = XmlAttr(root, "backupFormatVersion");
                if (versionText.Length > 0 &&
                    (!int.TryParse(versionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out backupFormatVersion)
                    || backupFormatVersion < 1 || backupFormatVersion > BackupFormatVersion))
                    throw new InvalidDataException("备份格式版本不受支持。");

                cfg.ViewGrid = XmlElementBool(root, "ViewGrid", true);
                cfg.ShowHidden = XmlElementBool(root, "ShowHidden", false);
                cfg.AutoScan = XmlElementBool(root, "AutoScan", true);
                cfg.AutoOrganizeDesktop = XmlElementBool(root, "AutoOrganizeDesktop", false);
                cfg.CloseToTray = XmlElementBool(root, "CloseToTray", false);
                string pageSizeText = XmlElementText(root, "DatabasePageSize", string.Empty);
                int pageSize;
                cfg.DatabasePageSize = int.TryParse(pageSizeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out pageSize)
                    ? NormalizeDatabasePageSize(pageSize) : DefaultDatabasePageSize;

                cfg.Favorites = ReadUniqueList(root, "Favorites/Item");
                cfg.Hidden = ReadUniqueList(root, "Hidden/Item");
                cfg.CustomCategories = ReadUniqueList(root, "CustomCategories/Item");
                cfg.ResourceCategories = ReadUniqueList(root, "ResourceCategories/Item");
                foreach (XmlNode n in root.SelectNodes("Collections/Item"))
                {
                    ResourceCollection c = new ResourceCollection();
                    c.Name = XmlAttr(n, "name");
                    c.Parent = XmlAttr(n, "parent");
                    c.ParentCollection = XmlAttr(n, "parentCollection");
                    c.Description = XmlAttr(n, "desc");
                    c.Cover = XmlAttr(n, "cover");
                    c.CoverFocusX = XmlAttributeFocus(n, "fx");
                    c.CoverFocusY = XmlAttributeFocus(n, "fy");
                    // 保留不完整项交给导入/恢复校验拒绝，不能在这里静默丢掉整棵集合节点。
                    if (c.Name.Length > 0 || c.Parent.Length > 0 || c.ParentCollection.Length > 0) cfg.Collections.Add(c);
                }
                foreach (XmlNode n in root.SelectNodes("CategoryOverrides/Item"))
                {
                    string k = XmlAttr(n, "key");
                    if (!string.IsNullOrEmpty(k)) cfg.CategoryOverride[k] = n.InnerText;
                }
                foreach (XmlNode n in root.SelectNodes("CategoryViewModes/Item"))
                {
                    string k = XmlAttr(n, "cat");
                    bool v;
                    if (!string.IsNullOrEmpty(k) && bool.TryParse(n.InnerText, out v))
                        cfg.CategoryViewMode[k] = v;
                }
                foreach (XmlNode n in root.SelectNodes("CategoryIconNames/Item"))
                {
                    string key = XmlAttr(n, "cat");
                    if (!string.IsNullOrEmpty(key)) cfg.CategoryIconNames[key] = n.InnerText;
                }
                cfg.ManageRootPath = XmlElementText(root, "ManageRootPath", string.Empty);
                cfg.FolderStorePath = XmlElementText(root, "FolderStorePath", string.Empty);
                cfg.FileStorePath = XmlElementText(root, "FileStorePath", string.Empty);
                cfg.ResourceStorePath = XmlElementText(root, "ResourceStorePath", string.Empty);
                foreach (XmlNode n in root.SelectNodes("ResourceStoreLocations/Item"))
                {
                    string path = XmlAttr(n, "path");
                    if (!string.IsNullOrWhiteSpace(path))
                        cfg.ResourceStoreLocations.Add(new ResourceStoreLocation(path, XmlAttributeBool(n, "enabled", true)));
                }
                cfg.ResourceStorePath = cfg.LegacyResourceStorePath();
                foreach (XmlNode n in root.SelectNodes("AddedItems/Item"))
                {
                    AddedEntry e = new AddedEntry();
                    e.Path = XmlAttr(n, "path");
                    e.Category = XmlAttr(n, "category");
                    e.IsFolder = XmlAttributeBool(n, "folder", false);
                    e.IsResource = XmlAttributeBool(n, "resource", false);
                    e.Name = XmlAttr(n, "name");
                    e.OriginPath = XmlAttr(n, "origin");
                    if (!string.IsNullOrEmpty(e.Path)) cfg.AddedItems.Add(e);
                }
                foreach (XmlNode n in root.SelectNodes("DesktopBackup/Item"))
                {
                    DesktopBackupEntry e = new DesktopBackupEntry();
                    e.OriginalPath = XmlAttr(n, "path");
                    e.CurrentPath = XmlAttr(n, "current");
                    e.IsShortcut = XmlAttributeBool(n, "shortcut", true);
                    e.IsDir = XmlAttributeBool(n, "dir", false);
                    e.IsCopy = XmlAttributeBool(n, "copy", false);
                    cfg.DesktopBackup.Add(e);
                }
                foreach (XmlNode n in root.SelectNodes("ItemOrders/Item"))
                {
                    string cat = XmlAttr(n, "cat");
                    if (string.IsNullOrEmpty(cat)) continue;
                    List<string> keys = new List<string>();
                    foreach (XmlNode k in n.SelectNodes("Key"))
                        if (!string.IsNullOrEmpty(k.InnerText)) keys.Add(k.InnerText);
                    cfg.ItemOrder[cat] = keys;
                }
                foreach (XmlNode n in root.SelectNodes("ItemCategories/Item"))
                {
                    string k = XmlAttr(n, "key");
                    if (string.IsNullOrEmpty(k)) continue;
                    List<string> cats = new List<string>();
                    foreach (XmlNode c in n.SelectNodes("Category"))
                        if (!string.IsNullOrEmpty(c.InnerText)) cats.Add(c.InnerText);
                    if (cats.Count > 0) cfg.ItemCategories[k] = cats;
                }
                foreach (XmlNode n in root.SelectNodes("ExcludedCategories/Item"))
                {
                    string k = XmlAttr(n, "key");
                    if (string.IsNullOrEmpty(k)) continue;
                    List<string> cats = new List<string>();
                    foreach (XmlNode c in n.SelectNodes("Category"))
                        AddUnique(cats, c.InnerText);
                    if (cats.Count > 0) cfg.ExcludedCategories[k] = cats;
                }
                cfg.SidebarOrder = ReadUniqueList(root, "SidebarOrder/Item");
                cfg.OrganizeCopy = XmlElementBool(root, "OrganizeCopy", false);
                cfg.OrganizeShortcut = XmlElementBool(root, "OrganizeShortcut", true);
                cfg.OrganizeFile = XmlElementBool(root, "OrganizeFile", true);
                cfg.OrganizeDir = XmlElementBool(root, "OrganizeDir", true);
            }
            catch (Exception ex)
            {
                cfg.LoadFailed = true;
                Paths.LogError(ex);
            }
            return cfg;
        }

        internal static bool IsCollectionEdit(string action)
        {
            return action == "OnCollectionEditSave" || action == "CreateCollectionUnder" || action == "MoveCollection";
        }

        /// <summary>保存配置；目录不存在自动创建，异常仅写日志不抛出。</summary>
        public bool Save([System.Runtime.CompilerServices.CallerMemberName] string action = "config.save")
        {
            if (LoadFailed)
            {
                // 读取失败的会话禁止覆盖保存：防止默认配置把用户原配置整体冲掉
                Paths.LogError(new InvalidOperationException("配置读取失败后拒绝覆盖保存: " + FilePath));
                return false;
            }
            bool saved = Database != null ? Database.Save(this, action) : ConfigDatabase.SaveDetached(this, FilePath, action);
            if (saved) return true;
            if (saveBatchDepth > 0)
            {
                // 后台批量操作（整理桌面、还原、自动收纳）里逐项保存：调用方已自行撤回失败的那一项。
                // 这里不能在工作线程上整体替换集合（界面线程可能正在读），也不能每项弹一次窗；
                // 只记下第一条原因，批量结束后由调用方在界面线程上 ReportSaveFailure 一次。
                if (saveBatchError == null) saveBatchError = string.IsNullOrEmpty(DatabaseError) ? "保存失败。" : DatabaseError;
                return false;
            }
            // 保存事务已整体回滚；此时内存里的差量修改仍指向未提交状态。若不立刻还原，
            // 下一次保存会再次提交同一批冲突，表现为“失败一次后本次会话再也保存不了”。
            bool collectionEdit = IsCollectionEdit(action);
            if (!ReloadFromDatabase(collectionEdit) && collectionEdit) LoadFailed = true;
            if (SaveFailed != null) SaveFailed(DatabaseError);
            return false;
        }

        [ThreadStatic] private static int saveBatchDepth;
        [ThreadStatic] private static string saveBatchError;

        /// <summary>在当前线程开始一段批量保存；必须与 EndSaveBatch 成对出现（try/finally）。</summary>
        internal static void BeginSaveBatch()
        {
            saveBatchDepth++;
        }

        /// <summary>结束当前线程的批量保存；最外层结束时返回期间第一条保存失败原因，没有失败返回 null。</summary>
        internal static string EndSaveBatch()
        {
            if (saveBatchDepth > 0) saveBatchDepth--;
            if (saveBatchDepth > 0) return null;
            string error = saveBatchError;
            saveBatchError = null;
            return error;
        }

        /// <summary>批量操作结束后在界面线程调用：恢复为数据库已提交状态，并只通知一次保存失败。</summary>
        internal void ReportSaveFailure(string error)
        {
            ReloadFromDatabase();
            DatabaseError = error;
            if (SaveFailed != null) SaveFailed(error);
        }

        /// <summary>保存失败后把当前对象恢复为数据库已提交状态；失败时保持原内存不动并记录日志。</summary>
        internal bool ReloadFromDatabase(bool collectionEdit = false)
        {
            if (Database == null) return false;
            try
            {
                AppConfig fresh = Database.Read(collectionEdit);
                if (fresh == null || fresh.LoadFailed) return false;
                ViewGrid = fresh.ViewGrid;
                ShowHidden = fresh.ShowHidden;
                AutoScan = fresh.AutoScan;
                AutoOrganizeDesktop = fresh.AutoOrganizeDesktop;
                DatabasePageSize = fresh.DatabasePageSize;
                CloseToTray = fresh.CloseToTray;
                Favorites = fresh.Favorites;
                Hidden = fresh.Hidden;
                CustomCategories = fresh.CustomCategories;
                ResourceCategories = fresh.ResourceCategories;
                Collections = fresh.Collections;
                CategoryOverride = fresh.CategoryOverride;
                AddedItems = fresh.AddedItems;
                DesktopBackup = fresh.DesktopBackup;
                CategoryViewMode = fresh.CategoryViewMode;
                CategoryIconNames = fresh.CategoryIconNames;
                ManageRootPath = fresh.ManageRootPath;
                FolderStorePath = fresh.FolderStorePath;
                FileStorePath = fresh.FileStorePath;
                ResourceStorePath = fresh.ResourceStorePath;
                ResourceStoreLocations = fresh.ResourceStoreLocations;
                ItemOrder = fresh.ItemOrder;
                ItemCategories = fresh.ItemCategories;
                ExcludedCategories = fresh.ExcludedCategories;
                SidebarOrder = fresh.SidebarOrder;
                OrganizeCopy = fresh.OrganizeCopy;
                OrganizeShortcut = fresh.OrganizeShortcut;
                OrganizeFile = fresh.OrganizeFile;
                OrganizeDir = fresh.OrganizeDir;
                LoadedLegacy = fresh.LoadedLegacy;
                DatabaseRevision = fresh.DatabaseRevision;
                // 保留本次失败原因给 SaveFailed 提示；下一次成功保存会自行清空。
                LoadFailed = false;
                return true;
            }
            catch (Exception ex)
            {
                Paths.LogError(new IOException("保存失败后重新加载已提交配置失败。", ex));
                return false;
            }
        }

        /// <summary>
        /// 保存配置到指定文件；目录不存在自动创建，异常仅写日志不抛出。
        /// 采用「先写临时文件再原子替换」，避免写入中途崩溃/断电损坏原配置。
        /// </summary>
        public bool SaveTo(string filePath)
        {
            lock (saveLock)
            {
                return SaveToLocked(filePath);
            }
        }

        private bool SaveToLocked(string filePath)
        {
            string tmp = null;
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                // 临时文件用同目录唯一名并以 CreateNew 独占创建：不能覆盖用户或别的程序已有的同名旁文件。
                tmp = UniqueSibling(filePath, ".tmp");
                XmlWriterSettings s = new XmlWriterSettings();
                s.Indent = true;
                s.Encoding = new System.Text.UTF8Encoding(false);
                using (FileStream stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (XmlWriter w = XmlWriter.Create(stream, s))
                {
                    WriteXml(w);
                }
                ReplaceAtomic(tmp, filePath);
                tmp = null;   // 已被移动到目标位置，不再需要清理
                return true;
            }
            catch (Exception ex)
            {
                Paths.LogError(new IOException("配置保存失败: " + filePath, ex));
                return false;
            }
            finally
            {
                // 只清理本次创建、还没换上去的临时文件
                if (tmp != null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); }
                    catch (Exception ex) { Paths.LogError(new IOException("清理保存临时文件失败: " + tmp, ex)); }
                }
            }
        }

        private static List<string> ReadUniqueList(XmlNode root, string path)
        {
            List<string> result = new List<string>(); HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (XmlNode node in root.SelectNodes(path)) if (!string.IsNullOrEmpty(node.InnerText) && seen.Add(node.InnerText)) result.Add(node.InnerText);
            return result;
        }

        internal XmlDocument ToDocument(bool includeAddedItems = true)
        {
            XmlDocument doc = new XmlDocument();
            using (MemoryStream stream = new MemoryStream())
            {
                using (XmlWriter writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), CloseOutput = false })) WriteXml(writer, includeAddedItems);
                stream.Position = 0;
                doc.Load(stream);
            }
            return doc;
        }

        private void WriteXml(XmlWriter w, bool includeAddedItems = true)
        {
            w.WriteStartElement("AppManagerConfig");
            w.WriteAttributeString("backupFormatVersion", BackupFormatVersion.ToString(CultureInfo.InvariantCulture));
            w.WriteElementString("ViewGrid", ViewGrid ? "true" : "false");
            w.WriteElementString("ShowHidden", ShowHidden ? "true" : "false");
            w.WriteElementString("AutoScan", AutoScan ? "true" : "false");
            w.WriteElementString("AutoOrganizeDesktop", AutoOrganizeDesktop ? "true" : "false");
            w.WriteElementString("DatabasePageSize",
                NormalizeDatabasePageSize(DatabasePageSize).ToString(CultureInfo.InvariantCulture));
            w.WriteElementString("CloseToTray", CloseToTray ? "true" : "false");
            w.WriteElementString("ManageRootPath", ManageRootPath ?? string.Empty);
            w.WriteElementString("FolderStorePath", FolderStorePath ?? string.Empty);
            w.WriteElementString("FileStorePath", FileStorePath ?? string.Empty);
            w.WriteElementString("ResourceStorePath", LegacyResourceStorePath());
            w.WriteStartElement("ResourceStoreLocations");
            foreach (ResourceStoreLocation location in ResourceStoreLocations ?? new List<ResourceStoreLocation>())
            {
                if (location == null || string.IsNullOrWhiteSpace(location.Path)) continue;
                w.WriteStartElement("Item");
                w.WriteAttributeString("path", location.Path);
                w.WriteAttributeString("enabled", location.Enabled ? "true" : "false");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            WriteList(w, "Favorites", Favorites);
            WriteList(w, "Hidden", Hidden);
            WriteList(w, "CustomCategories", CustomCategories);
            WriteList(w, "ResourceCategories", ResourceCategories);
            w.WriteStartElement("Collections");
            foreach (ResourceCollection c in Collections)
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("name", c.Name ?? string.Empty);
                w.WriteAttributeString("parent", c.Parent ?? string.Empty);
                w.WriteAttributeString("parentCollection", c.ParentCollection ?? string.Empty);
                w.WriteAttributeString("desc", c.Description ?? string.Empty);
                w.WriteAttributeString("cover", c.Cover ?? string.Empty);
                w.WriteAttributeString("fx", c.CoverFocusX.ToString("0.###", CultureInfo.InvariantCulture));
                w.WriteAttributeString("fy", c.CoverFocusY.ToString("0.###", CultureInfo.InvariantCulture));
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("CategoryOverrides");
            foreach (KeyValuePair<string, string> kv in CategoryOverride)
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("key", kv.Key);
                w.WriteString(kv.Value ?? string.Empty);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("ExcludedCategories");
            foreach (KeyValuePair<string, List<string>> kv in ExcludedCategories)
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("key", kv.Key);
                foreach (string cat in kv.Value) w.WriteElementString("Category", cat);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("CategoryViewModes");
            foreach (KeyValuePair<string, bool> kv in CategoryViewMode)
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("cat", kv.Key);
                w.WriteString(kv.Value ? "true" : "false");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("CategoryIconNames");
            foreach (KeyValuePair<string, string> kv in CategoryIconNames)
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("cat", kv.Key);
                w.WriteString(kv.Value ?? string.Empty);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("AddedItems");
            foreach (AddedEntry e in includeAddedItems ? AddedItems : new AddedEntryList())
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("path", e.Path ?? string.Empty);
                w.WriteAttributeString("category", e.Category ?? string.Empty);
                w.WriteAttributeString("folder", e.IsFolder ? "true" : "false");
                w.WriteAttributeString("resource", e.IsResource ? "true" : "false");
                w.WriteAttributeString("name", e.Name ?? string.Empty);
                if (!string.IsNullOrEmpty(e.OriginPath)) w.WriteAttributeString("origin", e.OriginPath);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("DesktopBackup");
            foreach (DesktopBackupEntry e in DesktopBackup)
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("path", e.OriginalPath ?? string.Empty);
                w.WriteAttributeString("current", e.CurrentPath ?? string.Empty);
                w.WriteAttributeString("shortcut", e.IsShortcut ? "true" : "false");
                w.WriteAttributeString("dir", e.IsDir ? "true" : "false");
                w.WriteAttributeString("copy", e.IsCopy ? "true" : "false");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("ItemOrders");
            foreach (KeyValuePair<string, List<string>> kv in ItemOrder)
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("cat", kv.Key);
                foreach (string key in kv.Value)
                    w.WriteElementString("Key", key ?? string.Empty);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("ItemCategories");
            foreach (KeyValuePair<string, List<string>> kv in ItemCategories)
            {
                w.WriteStartElement("Item");
                w.WriteAttributeString("key", kv.Key);
                foreach (string c in kv.Value)
                    w.WriteElementString("Category", c ?? string.Empty);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            WriteList(w, "SidebarOrder", SidebarOrder);
            w.WriteElementString("OrganizeCopy", OrganizeCopy ? "true" : "false");
            w.WriteElementString("OrganizeShortcut", OrganizeShortcut ? "true" : "false");
            w.WriteElementString("OrganizeFile", OrganizeFile ? "true" : "false");
            w.WriteElementString("OrganizeDir", OrganizeDir ? "true" : "false");
            w.WriteEndElement();
        }

        /// <summary>旧版字段始终写第一个启用位置；全部停用时留空，旧版本自行回退默认目录。</summary>
        private string LegacyResourceStorePath()
        {
            if (ResourceStoreLocations == null || ResourceStoreLocations.Count == 0) return ResourceStorePath ?? string.Empty;
            foreach (ResourceStoreLocation location in ResourceStoreLocations)
                if (location != null && location.Enabled && !string.IsNullOrWhiteSpace(location.Path)) return location.Path;
            return string.Empty;
        }

        /// <summary>在目标同目录生成一个本次独有的旁文件路径（不预先创建，调用方用 CreateNew 或 Move 占位）。</summary>
        private static string UniqueSibling(string target, string suffix)
        {
            string dir = Path.GetDirectoryName(target);
            string name = Path.GetFileName(target);
            return Path.Combine(string.IsNullOrEmpty(dir) ? "." : dir,
                "." + name + "." + Guid.NewGuid().ToString("N") + suffix);
        }

        private static void ReplaceAtomic(string tmp, string target)
        {
            if (!File.Exists(target))
            {
                File.Move(tmp, target);
                return;
            }
            try
            {
                File.Replace(tmp, target, null);
                return;
            }
            catch { }

            // File.Replace 不可用时的退路：目标先移到本次独有的备份名，不会动到别人的同名文件。
            string previous = UniqueSibling(target, ".previous");
            File.Move(target, previous);
            try
            {
                File.Move(tmp, target);
            }
            catch
            {
                if (!File.Exists(target) && File.Exists(previous)) File.Move(previous, target);
                throw;
            }
            try { File.Delete(previous); }
            catch (Exception ex) { Paths.LogError(new IOException("清理保存备份失败: " + previous, ex)); }
        }

        /// <summary>导出为备份包（.ambak，仅记录与设置，不含物理文件）。</summary>
        public bool ExportTo(string filePath)
        {
            return SaveTo(filePath);
        }

        /// <summary>把当前配置另存为带时间戳的快照副本，返回副本路径；失败返回 null。</summary>
        public string BackupSnapshot()
        {
            try
            {
                if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
                string bak = Path.Combine(Dir, "config.xml.bak-" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                return SaveTo(bak) ? bak : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("配置快照失败: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 从备份包导入配置；根节点或内容校验失败返回 null（调用方据此中止覆盖，避免脏数据）。
        /// </summary>
        public static AppConfig ImportFrom(string filePath)
        {
            if (!File.Exists(filePath)) return null;
            try
            {
                XmlDocument doc = SafeXml.Load(filePath);
                if (doc.DocumentElement == null || doc.DocumentElement.Name != "AppManagerConfig")
                    return null;
                AppConfig imported = ReadDocument(doc);
                return imported.LoadFailed ? null : imported;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("备份包校验失败: " + ex.Message);
                return null;
            }
        }

        // ===== 历史跨模式同名分类拆分 =====

        private const int SideResource = 1, SideSoftware = 2;

        /// <summary>
        /// 一次性拆分历史遗留的跨模式同名分类（新建/改名已禁止同名，这里处理禁止之前留下的数据）。
        /// 软件与资源分类在数据库里共用同名分组，改名或删除一侧会连带另一侧的覆盖、收录项、归属与排序。
        /// 规则：两边都是自定义分类时改资源一侧；一侧是另一模式的内置/保留名时改自定义的那一侧。
        /// 只迁移被改名一侧模式的条目；同一路径同时登记在两种模式时无法区分，归属两边都保留。
        /// 只改内存，调用方负责保存；没有重名时不改动任何数据，返回空列表（可重复调用）。
        /// 返回每项 { 旧名, 新名, "resource"/"software" }。
        /// </summary>
        internal List<string[]> SeparateCrossModeCategories()
        {
            List<string[]> renamed = new List<string[]>();
            foreach (string name in new List<string>(ResourceCategories))
                if (CustomCategories.Contains(name) || IsSoftwareSystemName(name))
                    renamed.Add(MoveCategorySide(name, true));
            foreach (string name in new List<string>(CustomCategories))
                if (IsResourceSystemName(name))
                    renamed.Add(MoveCategorySide(name, false));
            return renamed;
        }

        private static bool IsSoftwareSystemName(string name)
        {
            return Array.IndexOf(CategoryRules.BuiltIn, name) >= 0 || Array.IndexOf(CategoryRules.SoftwareReservedNames, name) >= 0;
        }

        private static bool IsResourceSystemName(string name)
        {
            return Array.IndexOf(CategoryRules.ResourceBuiltIn, name) >= 0 || Array.IndexOf(CategoryRules.ResourceReservedNames, name) >= 0;
        }

        private bool CategoryNameTaken(string name)
        {
            foreach (string n in CustomCategories) if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string n in ResourceCategories) if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            return IsSoftwareSystemName(name) || IsResourceSystemName(name) || CategoryRules.IsAnyReservedName(name);
        }

        /// <summary>条目键属于哪种模式：add: 键按收录记录判断（可能两边都有），其余（扫描到的软件）属于软件。</summary>
        private int KeySides(string key)
        {
            if (string.IsNullOrEmpty(key) || !key.StartsWith("add:", StringComparison.OrdinalIgnoreCase)) return SideSoftware;
            int sides = 0;
            foreach (AddedEntry e in AddedItems.ByPath(key.Substring(4))) sides |= e.IsResource ? SideResource : SideSoftware;
            return sides == 0 ? SideSoftware : sides;
        }

        private string[] MoveCategorySide(string oldName, bool resource)
        {
            int side = resource ? SideResource : SideSoftware;
            string suffix = resource ? "（资源）" : "（软件）";
            string newName = oldName + suffix;
            for (int i = 2; CategoryNameTaken(newName) || CategoryRules.ValidateName(newName) != null; i++)
                newName = oldName + suffix.Substring(0, suffix.Length - 1) + i + "）";

            List<string> list = resource ? ResourceCategories : CustomCategories;
            list[list.IndexOf(oldName)] = newName;
            if (!resource)
                for (int i = 0; i < SidebarOrder.Count; i++) if (SidebarOrder[i] == oldName) SidebarOrder[i] = newName;

            // 收录项：只改本模式的记录（软件、资源记录各自独立成行）
            foreach (AddedEntry e in AddedItems.InCategory(oldName))
                if (e.IsResource == resource) e.Category = newName;

            Dictionary<string, int> sides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Func<string, int> sideOf = delegate(string key)
            {
                int value;
                if (!sides.TryGetValue(key, out value)) { value = KeySides(key); sides[key] = value; }
                return value;
            };
            // 主分类覆盖是单值：只有完全属于本模式的条目才跟随改名，两边都登记的保持原值
            foreach (string key in new List<string>(CategoryOverride.Keys))
                if (CategoryOverride[key] == oldName && sideOf(key) == side) CategoryOverride[key] = newName;
            MoveMemberships(ItemCategories, oldName, newName, side, sideOf);
            MoveMemberships(ExcludedCategories, oldName, newName, side, sideOf);

            List<string> order;
            if (ItemOrder.TryGetValue(oldName, out order))
            {
                List<string> moved = new List<string>(), kept = new List<string>();
                foreach (string key in order)
                {
                    int s = sideOf(key);
                    if ((s & side) != 0) moved.Add(key);
                    if (s != side) kept.Add(key);
                }
                if (moved.Count > 0) ItemOrder[newName] = moved;
                if (kept.Count > 0) ItemOrder[oldName] = kept; else ItemOrder.Remove(oldName);
            }
            bool view;
            if (CategoryViewMode.TryGetValue(oldName, out view)) CategoryViewMode[newName] = view;
            string icon;
            if (CategoryIconNames.TryGetValue(CategoryIcons.ConfigKey(resource, oldName), out icon))
            {
                CategoryIconNames[CategoryIcons.ConfigKey(resource, newName)] = icon;
                CategoryIconNames.Remove(CategoryIcons.ConfigKey(resource, oldName));
            }
            if (resource) CollectionOps.RenameParent(this, oldName, newName);   // 集合只属于资源分类
            return new string[] { oldName, newName, resource ? "resource" : "software" };
        }

        /// <summary>额外归属/排除：完全属于本模式的条目改为新名；两边都登记的同时保留新旧两个名字。</summary>
        private static void MoveMemberships(Dictionary<string, List<string>> map, string oldName, string newName, int side, Func<string, int> sideOf)
        {
            foreach (KeyValuePair<string, List<string>> kv in map)
            {
                int index = kv.Value.IndexOf(oldName);
                if (index < 0) continue;
                int s = sideOf(kv.Key);
                if ((s & side) == 0) continue;
                if (s == side) kv.Value[index] = newName;
                else if (!kv.Value.Contains(newName)) kv.Value.Add(newName);
            }
        }

        /// <summary>
        /// 软件页面只收录软件：把软件侧收录的文件夹和非启动文件（启动文件见 Scanner.IsLauncherPath：exe/lnk/url/appref-ms）
        /// 转为资源条目，按类型进照片/视频/音乐/文档/压缩包，其余进「文件」。
        /// 同一路径已登记为资源时只删除软件侧记录；同一路径登记在多个软件分类时只保留一条转换。
        /// 同时清掉这些条目在软件分类上的主分类覆盖、额外归属、排除和排序；资源侧状态（资源分类、集合、排除、
        /// 两个页面共用的「常用」排序、收藏、隐藏）保持不变，只有新转换的条目撤销对目标分类的排除。
        /// 先读后改：读库全部在修改前完成，读取失败时内存不留半截改动。只改记录、不动磁盘文件；
        /// 只改内存，调用方负责保存。没有需要迁移的条目时不改动任何数据（可重复调用）。返回每项 { 路径, 资源分类 }。
        /// </summary>
        internal List<string[]> MigrateSoftwareFilesToResources()
        {
            List<AddedEntry> files = new List<AddedEntry>();
            List<string> paths = new List<string>();
            foreach (AddedEntry e in AddedItems.SoftwareEntries())
                if (e.IsFolder || !Scanner.IsLauncherPath(e.Path)) { files.Add(e); paths.Add(e.Path); }
            List<string[]> migrated = new List<string[]>();
            if (files.Count == 0) return migrated;
            // 一次批量查出同路径的全部记录（含资源记录），避免逐条查询各开一次数据库连接。
            Dictionary<string, List<AddedEntry>> rows = AddedItems.LookupMany(paths);

            // 条目键按路径不区分大小写匹配：历史大小写合并后，收录路径与关系键的大小写可能不同。
            Dictionary<string, string> targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> converted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AddedEntry e in files)
            {
                string key = "add:" + e.Path;
                if (targets.ContainsKey(key)) { AddedItems.Remove(e); continue; }
                AddedEntry resource = null;
                List<AddedEntry> same;
                if (rows.TryGetValue(e.Path, out same))
                    foreach (AddedEntry row in same)
                        if (row.IsResource) { resource = row; break; }
                if (resource != null)
                {
                    AddedItems.Remove(e);
                    targets[key] = resource.Category;
                }
                else
                {
                    e.Category = MediaRules.SuggestResourceCategory(e.Path, e.IsFolder);
                    e.IsResource = true;
                    targets[key] = e.Category;
                    converted.Add(key);
                }
                migrated.Add(new string[] { e.Path, targets[key] });
            }

            foreach (string key in new List<string>(CategoryOverride.Keys))
                if (targets.ContainsKey(key) && !IsResourceSide(CategoryOverride[key])) CategoryOverride.Remove(key);
            DropSoftwareRelations(ItemCategories, targets, null);
            DropSoftwareRelations(ExcludedCategories, targets, converted);
            foreach (string category in new List<string>(ItemOrder.Keys))
            {
                if (category == "常用" || IsResourceSide(category)) continue;   // 「常用」排序两个页面共用，不动
                List<string> order = ItemOrder[category];
                if (order == null) continue;
                if (order.RemoveAll(k => k != null && targets.ContainsKey(k)) > 0 && order.Count == 0) ItemOrder.Remove(category);
            }
            return migrated;
        }

        /// <summary>资源侧分类：资源内置/保留名、用户资源分类与集合键。</summary>
        private bool IsResourceSide(string category)
        {
            return CollectionKeys.IsCollectionKey(category) || IsResourceSystemName(category) || ResourceCategories.Contains(category);
        }

        /// <summary>
        /// 删除迁移条目在软件分类上的归属；revokeTarget 中的条目（新转换为资源的）同时撤销对目标资源分类的排除，
        /// 否则新收录记录会被旧排除挡住而看不到。已有资源记录的条目不撤销用户在资源页面设的排除。
        /// </summary>
        private void DropSoftwareRelations(Dictionary<string, List<string>> map, Dictionary<string, string> targets, HashSet<string> revokeTarget)
        {
            foreach (string key in new List<string>(map.Keys))
            {
                string target;
                if (!targets.TryGetValue(key, out target)) continue;
                bool revoke = revokeTarget != null && revokeTarget.Contains(key);
                List<string> list = map[key];
                if (list != null) list.RemoveAll(c => !IsResourceSide(c) || (revoke && c == target));
                if (list == null || list.Count == 0) map.Remove(key);
            }
        }

        /// <summary>校验导入内容中会参与键结构或磁盘还原的名称；返回 null 表示通过。</summary>
        internal string ValidateImportedContent(bool rejectCrossModeDuplicates)
        {
            HashSet<string> software = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> resources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in CategoryRules.BuiltIn) software.Add(name);
            foreach (string name in CategoryRules.ResourceBuiltIn) resources.Add(name);
            foreach (string name in CustomCategories)
            {
                string error = CategoryRules.ValidateName(name);
                if (error != null) return "软件分类「" + name + "」无效：" + error;
                if (!software.Add(name)) return "软件分类「" + name + "」重复。";
            }
            foreach (string name in ResourceCategories)
            {
                string error = CategoryRules.ValidateName(name);
                if (error != null) return "资源分类「" + name + "」无效：" + error;
                if (!resources.Add(name)) return "资源分类「" + name + "」重复。";
            }
            foreach (string name in software)
                if (CategoryRules.IsAnyReservedName(name))
                    return "软件分类「" + name + "」是系统保留名称。";
            foreach (string name in resources)
                if (CategoryRules.IsAnyReservedName(name)) return "资源分类「" + name + "」是系统保留名称。";
            if (rejectCrossModeDuplicates)
            {
                foreach (string name in resources)
                    if (software.Contains(name)) return "软件分类与资源分类不能同名：「" + name + "」。";
            }
            string collectionError = ValidateCollectionTree(resources);
            if (collectionError != null) return collectionError;
            return null;
        }

        /// <summary>校验整棵集合树及其成员引用；任何孤立、循环、越界或重复都拒绝，不做扁平化兜底。</summary>
        private string ValidateCollectionTree(HashSet<string> resourceCategories)
        {
            if (Collections == null) return "集合列表无效。";
            if (Collections.Count > CollectionKeys.MaxCollections)
                return "集合数量超过上限（最多 " + CollectionKeys.MaxCollections + " 个）。";

            CollectionIndex index = new CollectionIndex(Collections);
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Collections.Count; i++)
            {
                ResourceCollection collection = Collections[i];
                if (collection == null) return "集合列表中包含空项。";
                string error = CategoryRules.ValidateCollectionName(collection.Name);
                if (error != null) return "集合「" + collection.Name + "」无效：" + error;
                error = CategoryRules.ValidateCollectionName(collection.Parent);
                if (error != null) return "集合「" + collection.Name + "」的父分类「" + collection.Parent + "」无效：" + error;
                if (!resourceCategories.Contains(collection.Parent))
                    return "集合「" + collection.Name + "」引用了不存在的资源分类「" + collection.Parent + "」。";

                string key = CollectionKeys.GetKey(collection);
                if (key.Length > CollectionKeys.MaxKeyLength)
                    return "集合路径过长（最多 " + CollectionKeys.MaxKeyLength + " 个字符）：" + key;
                int depth = CollectionKeys.Depth(key);
                if (depth <= 0 || depth > CollectionKeys.MaxDepth)
                    return "集合嵌套层级超过上限（最多 " + CollectionKeys.MaxDepth + " 层）：" + key;
                if (!keys.Add(key)) return "集合「" + key + "」重复。";

                if (string.IsNullOrEmpty(collection.ParentCollection)) continue;
                string root, parentCollection, name;
                if (!CollectionKeys.TryParse(collection.ParentCollection, out root, out parentCollection, out name))
                    return "集合「" + key + "」的父集合键无效。";
                if (!string.Equals(root, collection.Parent, StringComparison.OrdinalIgnoreCase))
                    return "集合「" + key + "」与父集合不属于同一资源分类。";
            }

            for (int i = 0; i < Collections.Count; i++)
            {
                ResourceCollection collection = Collections[i];
                string key = CollectionKeys.GetKey(collection);
                string cursor = collection.ParentCollection;
                HashSet<string> chain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (!string.IsNullOrEmpty(cursor))
                {
                    if (!chain.Add(cursor)) return "集合「" + key + "」的父集合链存在循环或自引用。";
                    ResourceCollection parent;
                    if (!index.TryGet(cursor, out parent))
                        return "集合「" + key + "」引用了不存在的父集合「" + cursor + "」。";
                    if (!string.Equals(parent.Parent, collection.Parent, StringComparison.OrdinalIgnoreCase))
                        return "集合「" + key + "」的父集合根分类不一致。";
                    cursor = parent.ParentCollection;
                }
            }

            string referenceError = ValidateCollectionReferences(index);
            if (referenceError != null) return referenceError;
            return null;
        }

        /// <summary>校验所有可能保存集合键的配置，避免导入后出现成员或视图指向不存在的文件夹。</summary>
        private string ValidateCollectionReferences(CollectionIndex index)
        {
            foreach (KeyValuePair<string, List<string>> entry in ItemCategories)
                if (entry.Value != null)
                    foreach (string category in entry.Value)
                    {
                        if (!CollectionKeys.IsCollectionKey(category)) continue;
                        if (index.Find(category) == null) return "条目「" + entry.Key + "」的归属引用了不存在的集合「" + category + "」。";
                    }
            foreach (KeyValuePair<string, List<string>> entry in ExcludedCategories)
                if (entry.Value != null)
                    foreach (string category in entry.Value)
                    {
                        if (!CollectionKeys.IsCollectionKey(category)) continue;
                        if (index.Find(category) == null) return "条目「" + entry.Key + "」的排除项引用了不存在的集合「" + category + "」。";
                    }
            foreach (string category in ItemOrder.Keys)
                if (CollectionKeys.IsCollectionKey(category) && index.Find(category) == null)
                    return "排序配置引用了不存在的集合「" + category + "」。";
            foreach (string category in CategoryViewMode.Keys)
                if (CollectionKeys.IsCollectionKey(category) && index.Find(category) == null)
                    return "视图配置引用了不存在的集合「" + category + "」。";
            foreach (string category in CategoryIconNames.Keys)
            {
                string collectionKey;
                if (CollectionKeys.TryGetReferencedCollectionKey(category, out collectionKey) && index.Find(collectionKey) == null)
                    return "图标配置引用了不存在的集合「" + collectionKey + "」。";
            }
            foreach (string category in SidebarOrder)
                if (CollectionKeys.IsCollectionKey(category) && index.Find(category) == null)
                    return "侧栏配置引用了不存在的集合「" + category + "」。";
            return null;
        }

        /// <summary>
        /// 导入 .ambak 前的本机适配：保留本机存储路径，并只接收当前收纳目录内确实存在的桌面记录。
        /// 导入包里的 IsCopy 一律按搬家处理，避免伪造记录在“还原”时递归删除唯一副本。
        /// </summary>
        internal string PrepareAmbakImport(AppConfig local, out int droppedDesktop)
        {
            droppedDesktop = 0;
            if (local == null) return "当前配置不可用，已中止导入。";
            string error = ValidateImportedContent(true);
            if (error != null) return error;

            ManageRootPath = local.ManageRootPath;
            FolderStorePath = local.FolderStorePath;
            FileStorePath = local.FileStorePath;
            ResourceStorePath = local.ResourceStorePath;
            ResourceStoreLocations = new List<ResourceStoreLocation>();
            foreach (ResourceStoreLocation location in local.ResourceStoreLocations)
                if (location != null) ResourceStoreLocations.Add(location.Clone());

            List<DesktopBackupEntry> safe = new List<DesktopBackupEntry>();
            foreach (DesktopBackupEntry entry in DesktopBackup)
            {
                if (entry == null || string.IsNullOrEmpty(entry.CurrentPath)) { droppedDesktop++; continue; }
                string current;
                string original;
                try
                {
                    current = Path.GetFullPath(entry.CurrentPath);
                    original = Path.GetFullPath(entry.OriginalPath);
                }
                catch { droppedDesktop++; continue; }
                bool exists = entry.IsDir ? Directory.Exists(current) : File.Exists(current);
                if (!exists || !DesktopOrganizer.IsManagedBackupPath(current)
                    || !DesktopOrganizer.IsSafeRestoreTarget(original))
                {
                    droppedDesktop++;
                    continue;
                }
                entry.CurrentPath = current;
                entry.OriginalPath = original;
                entry.IsCopy = false;
                safe.Add(entry);
            }
            DesktopBackup = safe;
            return null;
        }

        // ===== 旧版配置导入 =====

        /// <summary>
        /// 导入旧版 &lt;appmanager&gt; 属性式配置：设置、分类、收藏/隐藏、视图、排序、
        /// 自定义条目、桌面收纳清单与网站统一换成新版字段；旧版 id 统一加 af: 前缀，
        /// 扫描时若路径键对不上，再按名称归一化回退匹配（见 Scanner.ApplyConfig）。
        /// </summary>
        private static void LoadLegacy(XmlNode root, AppConfig cfg)
        {
            XmlNode settings = root.SelectSingleNode("settings");
            if (settings != null)
            {
                cfg.ShowHidden = XmlAttributeBool(settings, "showHidden", false);
                cfg.AutoScan = XmlAttributeBool(settings, "autoscan", true);
                cfg.CloseToTray = XmlAttributeBool(settings, "closetotray", true);
                cfg.OrganizeCopy = XmlAttributeBool(settings, "organizecopy", false);
                cfg.OrganizeShortcut = XmlAttributeBool(settings, "organizescut", true);
                cfg.OrganizeFile = XmlAttributeBool(settings, "organizefile", true);
                cfg.OrganizeDir = XmlAttributeBool(settings, "organizedir", true);
                cfg.ViewGrid = !string.Equals(XmlAttr(settings, "view"), "list", StringComparison.OrdinalIgnoreCase);
                string manageRoot = XmlAttr(settings, "manageroot");
                if (manageRoot.Length > 0) cfg.ManageRootPath = manageRoot;
            }

            foreach (XmlNode n in root.SelectNodes("sidebarorder/item"))
            {
                string name = XmlAttr(n, "name");
                if (name.Length > 0) AddUnique(cfg.SidebarOrder, name);
            }

            foreach (XmlNode n in root.SelectNodes("categories/item"))
            {
                string id = XmlAttr(n, "id");
                string cat = XmlAttr(n, "category");
                if (id.Length > 0 && cat.Length > 0) cfg.CategoryOverride["af:" + id] = cat;
            }

            foreach (XmlNode n in root.SelectNodes("usercategories/item"))
            {
                string name = XmlAttr(n, "name");
                if (name.Length > 0) AddUnique(cfg.CustomCategories, name);
            }

            foreach (XmlNode n in root.SelectNodes("pinned/id"))
            {
                string id = (n.InnerText ?? string.Empty).Trim();
                if (id.Length > 0) AddUnique(cfg.Favorites, "af:" + id);
            }

            foreach (XmlNode n in root.SelectNodes("hidden/id"))
            {
                string id = (n.InnerText ?? string.Empty).Trim();
                if (id.Length > 0) AddUnique(cfg.Hidden, "af:" + id);
            }

            // 旧版「已移除」= 不再出现在列表里，对应新版的隐藏项
            foreach (XmlNode n in root.SelectNodes("removed/id"))
            {
                string id = (n.InnerText ?? string.Empty).Trim();
                if (id.Length > 0) AddUnique(cfg.Hidden, "af:" + id);
            }

            foreach (XmlNode n in root.SelectNodes("views/item"))
            {
                string scope = XmlAttr(n, "scope");
                if (scope.Length > 0 && !string.Equals(scope, "soft", StringComparison.OrdinalIgnoreCase)) continue;
                string cat = XmlAttr(n, "category");
                if (cat.Length == 0) continue;
                cfg.CategoryViewMode[cat] =
                    !string.Equals(XmlAttr(n, "mode"), "list", StringComparison.OrdinalIgnoreCase);
            }

            foreach (XmlNode v in root.SelectNodes("orders/view"))
            {
                string key = XmlAttr(v, "key");
                int bar = key.IndexOf('|');
                string scope = bar > 0 ? key.Substring(0, bar) : string.Empty;
                string cat = bar > 0 ? key.Substring(bar + 1) : key;
                if (cat.Length == 0) continue;
                if (scope.Length > 0 && !string.Equals(scope, "soft", StringComparison.OrdinalIgnoreCase)) continue;
                List<string> ids = new List<string>();
                foreach (XmlNode e in v.SelectNodes("id"))
                {
                    string id = (e.InnerText ?? string.Empty).Trim();
                    if (id.Length > 0) ids.Add("af:" + id);
                }
                if (ids.Count > 0) cfg.ItemOrder[cat] = ids;
            }

            // 旧版自定义条目（软件/文件/文件夹）→ 新版「已添加条目」；网址类条目属废弃设计，不再迁移
            foreach (XmlNode e in root.SelectNodes("custom/entry"))
            {
                string kind = XmlAttr(e, "kind");
                if (string.Equals(kind, "url", StringComparison.OrdinalIgnoreCase)) continue;
                AddedEntry item = new AddedEntry();
                item.Name = XmlAttr(e, "name");
                item.Path = XmlAttr(e, "target");
                item.IsFolder = string.Equals(kind, "folder", StringComparison.OrdinalIgnoreCase);
                item.Category = XmlAttr(e, "category");
                if (item.Path.Length == 0) continue;
                if (item.Name.Length == 0) item.Name = Path.GetFileNameWithoutExtension(item.Path);
                cfg.AddedItems.Add(item);
            }

            // 旧版桌面收纳清单（文件相对 DesktopStash 目录）→ 新版还原清单
            foreach (XmlNode e in root.SelectNodes("stash/entry"))
            {
                DesktopBackupEntry en = new DesktopBackupEntry();
                string file = XmlAttr(e, "file");
                en.OriginalPath = XmlAttr(e, "original");
                en.IsDir = XmlAttributeBool(e, "dir", false);
                en.IsCopy = XmlAttributeBool(e, "copy", false);
                en.IsShortcut = !en.IsDir;
                if (file.Length == 0 || en.OriginalPath.Length == 0) continue;
                en.CurrentPath = Path.Combine(Paths.LegacyStashDir, file.Replace('/', '\\'));
                cfg.DesktopBackup.Add(en);
            }

            // 旧版网站条目属废弃设计，不再迁移
        }

        /// <summary>首次导入旧版配置时，把原文件另存一份 config.legacy.xml 供回查。</summary>
        private static void BackupLegacyFile(string filePath)
        {
            try
            {
                string bak = Path.Combine(Paths.DataDir, "config.legacy.xml");
                if (!File.Exists(bak) && File.Exists(filePath)) File.Copy(filePath, bak, false);
            }
            catch { }
        }

        // ===== 私有辅助 =====

        private static void AddUnique(List<string> list, string value)
        {
            if (!string.IsNullOrEmpty(value) && !list.Contains(value)) list.Add(value);
        }

        private static bool XmlElementBool(XmlNode parent, string name, bool def)
        {
            XmlNode n = parent.SelectSingleNode(name);
            if (n == null) return def;
            bool v;
            return bool.TryParse(n.InnerText, out v) ? v : def;
        }

        private static string XmlElementText(XmlNode parent, string name, string def)
        {
            XmlNode n = parent.SelectSingleNode(name);
            return n == null ? def : (n.InnerText ?? def);
        }

        private static bool XmlAttributeBool(XmlNode node, string attr, bool def)
        {
            string v = (node.Attributes != null && node.Attributes[attr] != null)
                ? node.Attributes[attr].Value : null;
            bool b;
            return v != null && bool.TryParse(v, out b) ? b : def;
        }

        private static string XmlAttr(XmlNode node, string attr)
        {
            return (node.Attributes != null && node.Attributes[attr] != null)
                ? node.Attributes[attr].Value : string.Empty;
        }

        /// <summary>读取封面取景焦点（0~1）：缺省或非法值回退居中，越界夹紧。</summary>
        private static float XmlAttributeFocus(XmlNode node, string attr)
        {
            string v = XmlAttr(node, attr);
            float f;
            if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f)) return 0.5F;
            if (f < 0F) return 0F;
            if (f > 1F) return 1F;
            return f;
        }

        private static void WriteList(XmlWriter w, string name, List<string> list)
        {
            w.WriteStartElement(name);
            foreach (string item in list)
            {
                w.WriteElementString("Item", item ?? string.Empty);
            }
            w.WriteEndElement();
        }
    }
}
