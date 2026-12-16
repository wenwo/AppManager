using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using AppManager.Controls;

namespace AppManager
{
    public partial class MainForm
    {
        private const int DatabasePageSize = 200;
        private string databaseContext;
        private int databasePageNumber;
        private int databasePagerHover = -1;   // 悬停的分页按钮：-1 无，0 上一页，1 下一页
        private CatalogPage databasePage;
        private readonly List<CatalogPage> databaseCursors = new List<CatalogPage>();
        private readonly Dictionary<string, CatalogPage> databaseSummaries = new Dictionary<string, CatalogPage>();
        // 集合/分类摘要按「数据库实例 + 修订号 + 显示隐藏项」缓存，切换分类不再重复查询；任一变化即整体失效。
        private string databaseSummaryStamp;
        private ConfigDatabase databaseSummaryStore;
        // 摘要独有的条目（不在保留池中）：随摘要缓存存活，摘要失效时释放图标，不占保留池上限。
        private readonly List<AppInfo> databaseSummaryOwned = new List<AppInfo>();
        // 非安全时机（未换代的图标加载可能仍在回写）失效的摘要条目：推迟到下次 RefreshGrid 换代后再释放。
        private readonly List<AppInfo> databaseDeferredDisposals = new List<AppInfo>();
        // 集合侧边栏封面的批量查询缓存：与摘要同一失效口径（Revision|ShowHidden|分类），
        // 保存后一次 GROUP BY 重建，不再逐集合分页查询。条目走保留池，失效时只清空映射。
        private readonly Dictionary<string, AppInfo> collectionCoverImages = new Dictionary<string, AppInfo>(StringComparer.Ordinal);
        private readonly Dictionary<string, AppInfo> collectionCoverFirst = new Dictionary<string, AppInfo>(StringComparer.Ordinal);
        private readonly HashSet<string> collectionCoverImageRequested = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> collectionCoverFirstRequested = new HashSet<string>(StringComparer.Ordinal);
        private string collectionCoverStamp;
        // 跨分类/分页保留的条目对象（持有已加载图标），按 Key 复用；超过上限时只留当前页。
        private readonly Dictionary<string, AppInfo> databaseRetained = new Dictionary<string, AppInfo>(StringComparer.Ordinal);
        private const int DatabaseRetainedLimit = 1000;
        private Rectangle databasePrevious, databaseNext;
        private bool databaseMetadataRunning;
        private System.Windows.Forms.Timer databaseMetadataRetryTimer;
        private const int DatabaseMetadataRetryDelayMs = 30000;
        private const int DatabaseMetadataRetryMaxDelayMs = 24 * 60 * 60 * 1000;

        private void BindDatabaseErrors()
        {
            config.SaveFailed += delegate(string error)
            {
                RunOnUi(delegate
                {
                    ReloadUiAfterSaveFailure();
                    MessageDialog.Show(this, "变更未保存，已恢复为数据库中的原数据。\n" + error, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
            };
        }

        /// <summary>保存失败后配置已回滚到数据库状态：重建依赖配置的运行时对象并刷新列表。</summary>
        private void ReloadUiAfterSaveFailure()
        {
            if (!_ready || IsDisposed || Disposing) return;
            InvalidateAddedIndex();
            scanner = new Scanner(config);
            organizer = new DesktopOrganizer(config);
            if (currentCollection != null && FindCollectionByKey(currentCollection) == null) currentCollection = null;
            grid.GridMode = GetCategoryGridMode(currentCategory);
            RestoreViewToggle(grid.GridMode);
            SyncHeaderStrip();
            if (settingsPage != null) BindSettingsPage();
            StartAutoScan();
            RebuildSidebar();
            StartScan();
            Invalidate();
        }

        private void ScheduleDatabaseMetadata()
        {
            if (databaseMetadataRunning || config.Database == null) return;
            if (databaseMetadataRetryTimer != null) databaseMetadataRetryTimer.Stop();
            databaseMetadataRunning = true;
            ConfigDatabase store = config.Database;
            ThreadPool.QueueUserWorkItem(delegate
            {
                MetadataIndexOutcome outcome = MetadataIndexOutcome.Canceled;
                long nextRetryUtcTicks = 0;
                try
                {
                    outcome = store.IndexMetadata(delegate { return IsDisposed || Disposing || config.Database != store; });
                    if (outcome == MetadataIndexOutcome.RetryPending) nextRetryUtcTicks = store.NextMetadataRetryUtcTicks();
                }
                catch (Exception ex) { Paths.LogError(ex); }
                RunOnUi(delegate
                {
                    databaseMetadataRunning = false;
                    if (IsDisposed || Disposing || config.Database != store) return;
                    if (listSortColumn == "size" || listSortColumn == "time") { databaseContext = null; RefreshGrid(true); }
                    if (outcome == MetadataIndexOutcome.MorePending) ScheduleDatabaseMetadata();
                    else if (outcome == MetadataIndexOutcome.RetryPending) ScheduleDatabaseMetadataRetry(nextRetryUtcTicks);
                });
            });
        }

        private void ScheduleDatabaseMetadataRetry(long nextRetryUtcTicks)
        {
            if (IsDisposed || Disposing || config.Database == null) return;
            int delay = DatabaseMetadataRetryDelayMs;
            if (nextRetryUtcTicks > 0)
            {
                long remaining = nextRetryUtcTicks - DateTime.UtcNow.Ticks;
                delay = remaining <= 0
                    ? 1000
                    : (int)Math.Min((long)DatabaseMetadataRetryMaxDelayMs,
                        Math.Max(1000L, remaining / TimeSpan.TicksPerMillisecond));
            }
            if (databaseMetadataRetryTimer == null)
            {
                databaseMetadataRetryTimer = new System.Windows.Forms.Timer();
                databaseMetadataRetryTimer.Tick += delegate
                {
                    databaseMetadataRetryTimer.Stop();
                    ScheduleDatabaseMetadata();
                };
            }
            databaseMetadataRetryTimer.Stop();
            databaseMetadataRetryTimer.Interval = delay;
            databaseMetadataRetryTimer.Start();
        }

        private void DisposeDatabaseMetadataRetryTimer()
        {
            if (databaseMetadataRetryTimer == null) return;
            databaseMetadataRetryTimer.Stop();
            databaseMetadataRetryTimer.Dispose();
            databaseMetadataRetryTimer = null;
        }

        private List<AppInfo> ReadDatabasePage(string keyword)
        {
            // 搜索与浏览使用同一精确分组键：集合优先，否则左侧当前分类；集合只查直接成员。
            string category = !string.IsNullOrEmpty(currentCollection) ? currentCollection : currentCategory;
            string context = category + "\n" + contentMode + "\n" + keyword + "\n" + config.ShowHidden + "\n" + listSortColumn + "\n" + listSortAsc + "\n" + config.Database.Revision;
            if (context != databaseContext)
            {
                databaseContext = context; databasePageNumber = 0; databaseCursors.Clear();
            }
            // RefreshGrid 已在锁内换代，旧图标任务不会再回写：此时释放推迟的摘要条目图标
            DisposeIcons(databaseDeferredDisposals);
            databaseDeferredDisposals.Clear();
            CatalogPage after = databasePageNumber == 0 ? null : databaseCursors[databasePageNumber - 1];
            databasePage = config.Database.Page(category, contentMode == SidebarControl.ContentMode.Website, config.ShowHidden,
                keyword, DatabasePageSize, after, listSortColumn == "name", listSortColumn != null && !listSortAsc, listSortColumn,
                null, category);
            if (databasePageNumber < databaseCursors.Count) databaseCursors[databasePageNumber] = databasePage;
            else databaseCursors.Add(databasePage);
            scanner.ApplyConfig(databasePage.Items);
            // 复用看过的条目对象及其图标/元数据缓存：切回分类时图标立即可用，不再先空白再逐个出现。
            for (int i = 0; i < databasePage.Items.Count; i++) databasePage.Items[i] = RetainDatabaseItem(databasePage.Items[i]);
            TrimDatabaseRetained(databasePage.Items);
            categoryTotal = databasePage.Total;
            return databasePage.Items;
        }

        /// <summary>同键且图标来源未变时复用保留对象并刷新其字段；否则以新对象替换并释放旧图标。</summary>
        private AppInfo RetainDatabaseItem(AppInfo fresh)
        {
            return RetainDatabaseItem(fresh, true);
        }

        /// <summary>
        /// replace=false（摘要）：只复用保留池中已有的同源对象，其余条目归摘要所有，
        /// 既不撑大保留池，也不替换当前页仍在显示的对象。
        /// </summary>
        private AppInfo RetainDatabaseItem(AppInfo fresh, bool replace)
        {
            if (string.IsNullOrEmpty(fresh.Key)) { if (!replace) databaseSummaryOwned.Add(fresh); return fresh; }
            AppInfo old;
            if (databaseRetained.TryGetValue(fresh.Key, out old))
            {
                if (old.TargetPath == fresh.TargetPath && old.Name == fresh.Name && old.ShortcutPath == fresh.ShortcutPath
                    && old.DisplayIcon == fresh.DisplayIcon && old.IsUwp == fresh.IsUwp && old.IsFolder == fresh.IsFolder)
                {
                    old.InstallLocation = fresh.InstallLocation; old.UninstallString = fresh.UninstallString;
                    old.Category = fresh.Category; old.IsFavorite = fresh.IsFavorite; old.IsHidden = fresh.IsHidden;
                    old.IsDesktop = fresh.IsDesktop; old.IsFile = fresh.IsFile; old.Source = fresh.Source; old.DatabaseKind = fresh.DatabaseKind;
                    return old;
                }
                if (!replace) { databaseSummaryOwned.Add(fresh); return fresh; }
                // 仅在 ReadDatabasePage（已换代）中替换：旧对象若被缓存摘要引用，令摘要失效后重查，不再沿用旧对象
                DisposeIcons(new List<AppInfo> { old });
                databaseSummaryStamp = null;
            }
            else if (!replace) { databaseSummaryOwned.Add(fresh); return fresh; }
            databaseRetained[fresh.Key] = fresh;
            return fresh;
        }

        /// <summary>保留池超限时释放当前页以外的条目图标（页内对象继续保留）。</summary>
        private void TrimDatabaseRetained(List<AppInfo> keep)
        {
            if (databaseRetained.Count <= DatabaseRetainedLimit) return;
            ReleaseDatabaseRetained(keep);
        }

        /// <summary>
        /// 从保留池移除 keep 以外的条目并释放其图标；摘要引用这些条目，一并失效。
        /// 仅在图标加载已换代时调用（ReadDatabasePage / SwapApps 锁内）。
        /// </summary>
        private void ReleaseDatabaseRetained(List<AppInfo> keep)
        {
            ClearDatabaseSummaries(true);
            HashSet<AppInfo> current = new HashSet<AppInfo>(keep);
            List<string> keys = new List<string>();
            List<AppInfo> drop = new List<AppInfo>();
            foreach (KeyValuePair<string, AppInfo> kv in databaseRetained)
            {
                if (current.Contains(kv.Value)) continue;
                keys.Add(kv.Key); drop.Add(kv.Value);
            }
            foreach (string key in keys) databaseRetained.Remove(key);
            DisposeIcons(drop);
        }

        private CatalogPage DatabaseSummary(string key)
        {
            string stamp = config.Database.Revision + "|" + config.ShowHidden;
            if (!ReferenceEquals(databaseSummaryStore, config.Database) || stamp != databaseSummaryStamp)
            {
                ClearDatabaseSummaries(false);   // 任意时机都可能走到这里：摘要条目图标推迟释放
                databaseSummaryStore = config.Database;
                databaseSummaryStamp = stamp;
            }
            CatalogPage value;
            if (!databaseSummaries.TryGetValue(key, out value))
            {
                value = config.Database.Page(key, true, config.ShowHidden, "", 60, null, true, false);
                // 与当前页共用同一对象：已加载的图标直接用于集合封面，封面所需图标也不必重复加载。
                scanner.ApplyConfig(value.Items);
                for (int i = 0; i < value.Items.Count; i++) value.Items[i] = RetainDatabaseItem(value.Items[i], false);
                databaseSummaries[key] = value;
            }
            return value;
        }

        /// <summary>
        /// 集合侧边栏封面候选的批量缓存：一次 GROUP BY 取当前分类每个集合的首个图片成员；
        /// 无图片成员的集合在首次需要时再批量取首个成员（图标版式化兜底）。
        /// 首个图片成员封面解码失败时回退首个成员，不再逐个尝试后续图片成员。
        /// </summary>
        private void EnsureCollectionCovers(IEnumerable<string> visibleKeys)
        {
            if (config.Database == null || visibleKeys == null) return;
            string stamp = config.Database.Revision + "|" + config.ShowHidden + "|" + currentCategory;
            if (!string.Equals(stamp, collectionCoverStamp, StringComparison.Ordinal))
            {
                collectionCoverStamp = stamp;
                collectionCoverImages.Clear();
                collectionCoverFirst.Clear();
                collectionCoverImageRequested.Clear();
                collectionCoverFirstRequested.Clear();
            }

            List<string> imageMissing = new List<string>();
            List<string> firstMissing = new List<string>();
            foreach (string key in visibleKeys)
            {
                if (string.IsNullOrEmpty(key)) continue;
                if (collectionCoverImageRequested.Add(key)) imageMissing.Add(key);
            }
            if (imageMissing.Count > 0)
            {
                RetainCoverMembers(config.Database.CollectionFirstMembers(imageMissing, config.ShowHidden, true), collectionCoverImages);
                for (int i = 0; i < imageMissing.Count; i++)
                {
                    string key = imageMissing[i];
                    AppInfo image;
                    if (collectionCoverImages.TryGetValue(key, out image)
                        && !IsCoverFailed(image.TargetPath, CollectionSidebar.ThumbSize, CollectionSidebar.ThumbSize)) continue;
                    if (collectionCoverFirstRequested.Add(key)) firstMissing.Add(key);
                }
            }
            if (firstMissing.Count > 0)
                RetainCoverMembers(config.Database.CollectionFirstMembers(firstMissing, config.ShowHidden, false), collectionCoverFirst);
        }

        private AppInfo CollectionCoverFallback(string key)
        {
            AppInfo value;
            return collectionCoverFirst.TryGetValue(key, out value) ? value : null;
        }

        /// <summary>与 DatabaseSummary 同口径：先套用扫描配置再进保留池，图标随保留池统一释放。</summary>
        private void RetainCoverMembers(Dictionary<string, AppInfo> found, Dictionary<string, AppInfo> target)
        {
            List<AppInfo> items = new List<AppInfo>(found.Values);
            scanner.ApplyConfig(items);
            foreach (KeyValuePair<string, AppInfo> kv in found) target[kv.Key] = RetainDatabaseItem(kv.Value, false);
        }

        /// <summary>
        /// 摘要整体失效：共享对象归保留池管理，只释放摘要独有条目的图标。
        /// safe=true 表示图标加载已换代，可立即释放；否则推迟到下次 ReadDatabasePage。
        /// </summary>
        private void ClearDatabaseSummaries(bool safe)
        {
            databaseSummaries.Clear();
            databaseSummaryStamp = null;
            if (safe)
            {
                DisposeIcons(databaseSummaryOwned);
                DisposeIcons(databaseDeferredDisposals);
                databaseDeferredDisposals.Clear();
            }
            else databaseDeferredDisposals.AddRange(databaseSummaryOwned);
            databaseSummaryOwned.Clear();
        }

        private bool LayoutDatabasePaging(Rectangle footer)
        {
            databasePrevious = databaseNext = Rectangle.Empty;
            if (config.Database == null || databasePage == null || settingsOpen || !grid.Visible || categoryTotal <= DatabasePageSize)
            {
                databasePagerHover = -1;
                return false;
            }
            databaseNext = new Rectangle(footer.Right - Dpi(90), footer.Top + Dpi(6), Dpi(76), footer.Height - Dpi(12));
            databasePrevious = new Rectangle(databaseNext.Left - Dpi(90), databaseNext.Top, Dpi(76), databaseNext.Height);
            return true;
        }

        private void PaintDatabasePagingSummary(Graphics graphics, Rectangle footer)
        {
            if (databasePrevious.IsEmpty) return;
            using (Brush disabled = new SolidBrush(Theme.TextSecondary))
                Draw.DrawStringLeft(graphics, "第 " + (databasePageNumber + 1) + " 页 · 共 " + categoryTotal + " 项", Theme.CaptionFont,
                    disabled, new Rectangle(footer.Left + Dpi(16), footer.Top, Math.Max(0, databasePrevious.Left - footer.Left - Dpi(24)), footer.Height));
        }

        private void PaintDatabasePagingButtons(Graphics graphics)
        {
            if (databasePrevious.IsEmpty || databaseNext.IsEmpty) return;
            bool hasPrevious = databasePageNumber > 0;
            bool hasNext = (databasePageNumber + 1L) * DatabasePageSize < categoryTotal;
            using (Brush enabled = new SolidBrush(Theme.TextPrimary))
            using (Brush disabled = new SolidBrush(Theme.TextTertiary))
            {
                PaintDatabasePagingButton(graphics, databasePrevious, "上一页", hasPrevious, databasePagerHover == 0, enabled, disabled);
                PaintDatabasePagingButton(graphics, databaseNext, "下一页", hasNext, databasePagerHover == 1, enabled, disabled);
            }
        }

        /// <summary>分页按钮：不可用时用更浅的禁用色，悬停时加一层底色，和底部其它按钮的反馈保持一致。</summary>
        private void PaintDatabasePagingButton(Graphics graphics, Rectangle bounds, string text, bool enabled, bool hover, Brush enabledBrush, Brush disabledBrush)
        {
            if (bounds.IsEmpty) return;
            if (enabled && hover)
            {
                Rectangle background = Rectangle.Inflate(bounds, -Dpi(2), -Dpi(4));
                using (SolidBrush fill = new SolidBrush(Theme.RowHover))
                    Draw.FillRoundedRect(graphics, fill, background, Dpi(Theme.RadiusControl));
            }
            Draw.DrawStringLeft(graphics, text, Theme.ButtonFont, enabled ? enabledBrush : disabledBrush, bounds);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            UpdateDatabasePagerHover(e.Location);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            UpdateDatabasePagerHover(Point.Empty);
        }

        /// <summary>记录光标落在哪个分页按钮上，只重绘底栏，避免整个内容区闪烁。</summary>
        private void UpdateDatabasePagerHover(Point location)
        {
            int hover = -1;
            if (!databasePrevious.IsEmpty && databasePrevious.Contains(location)) hover = 0;
            else if (!databaseNext.IsEmpty && databaseNext.Contains(location)) hover = 1;
            if (hover == databasePagerHover) return;
            databasePagerHover = hover;
            InvalidateContentFooter();
        }

        private bool HandleDatabasePaging(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || config.Database == null || !grid.Visible || settingsOpen) return false;
            if (databasePrevious.Contains(e.Location))
            {
                if (databasePageNumber > 0) { databasePageNumber--; RefreshGrid(); }
                return true;
            }
            if (databaseNext.Contains(e.Location))
            {
                if ((databasePageNumber + 1L) * DatabasePageSize < categoryTotal) { databasePageNumber++; RefreshGrid(); }
                return true;
            }
            return false;
        }
    }
}
