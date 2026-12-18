using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Threading;
using AppManager.Controls;

namespace AppManager
{
    public partial class MainForm
    {
        private string databaseContext;
        private int databasePageNumber;
        private int databasePagerHover = -1;   // 悬停的分页按钮：-1 无，0 上一页，1 下一页，2 每页数量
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
        private Rectangle databasePrevious, databaseNext, databasePageSize, databasePageInfo;
        private DateTime databasePageSizeMenuClosedUtc = DateTime.MinValue;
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
                    if (!config.LoadFailed) ReloadUiAfterSaveFailure();
                    string message = config.LoadFailed ? "无法重新读取数据，已暂停写入。请重启应用。" : "变更未保存，已恢复为数据库中的原数据。";
                    MessageDialog.Show(this, message + "\n" + error, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            StartScan(!collectionInfo.IsEditing);   // 扫描遮罩不能盖住冲突后仍可复制的草稿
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
            int pageSize = CurrentDatabasePageSize;
            string context = category + "\n" + contentMode + "\n" + keyword + "\n" + config.ShowHidden + "\n"
                + listSortColumn + "\n" + listSortAsc + "\n" + pageSize + "\n" + config.Database.Revision;
            if (context != databaseContext)
            {
                databaseContext = context; databasePageNumber = 0; databaseCursors.Clear();
            }
            // RefreshGrid 已在锁内换代，旧图标任务不会再回写：此时释放推迟的摘要条目图标
            DisposeIcons(databaseDeferredDisposals);
            databaseDeferredDisposals.Clear();
            CatalogPage after = databasePageNumber == 0 ? null : databaseCursors[databasePageNumber - 1];
            databasePage = config.Database.Page(category, contentMode == SidebarControl.ContentMode.Website, config.ShowHidden,
                keyword, pageSize, after, listSortColumn == "name", listSortColumn != null && !listSortAsc, listSortColumn,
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

        private int CurrentDatabasePageSize
        {
            get
            {
                return AppConfig.NormalizeDatabasePageSize(config == null
                    ? AppConfig.DefaultDatabasePageSize : config.DatabasePageSize);
            }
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
            databasePrevious = databaseNext = databasePageSize = databasePageInfo = Rectangle.Empty;
            if (config.Database == null || databasePage == null || settingsOpen || !grid.Visible || categoryTotal <= 0)
            {
                databasePagerHover = -1;
                return false;
            }

            int pad = Dpi(16);
            int gap = Dpi(8);
            int groupGap = Dpi(12);
            int buttonWidth = Dpi(56);
            int controlHeight = Math.Max(0, footer.Height - Dpi(12));
            int top = footer.Top + Dpi(6);
            int pageSize = CurrentDatabasePageSize;

            int sizeWidth = Math.Max(Dpi(78), MeasureTextWidth(DatabasePageSizeLabel(pageSize), Theme.ButtonFont) + Dpi(36));
            databasePageSize = new Rectangle(footer.Right - pad - sizeWidth, top, sizeWidth, controlHeight);
            databaseNext = new Rectangle(databasePageSize.Left - groupGap - buttonWidth, top, buttonWidth, controlHeight);

            // 中间信息按可出现的最大页号和最大本页条数预留宽度，翻页时按钮位置保持稳定。
            int pageCount = DatabasePageCount(categoryTotal, pageSize);
            string widestInfo = DatabasePagingInfoText(Math.Max(0, pageCount - 1), pageSize, categoryTotal,
                Math.Min(pageSize, categoryTotal));
            int infoWidth = MeasureTextWidth(widestInfo, Theme.CaptionFont) + Dpi(4);
            int fixedWidth = buttonWidth * 2 + sizeWidth + groupGap + gap * 2;
            int availableInfo = Math.Max(0, footer.Width - pad * 2 - fixedWidth);
            if (infoWidth > availableInfo) infoWidth = availableInfo;
            if (infoWidth > 0)
            {
                databasePageInfo = new Rectangle(databaseNext.Left - gap - infoWidth, top, infoWidth, controlHeight);
                databasePrevious = new Rectangle(databasePageInfo.Left - gap - buttonWidth, top, buttonWidth, controlHeight);
            }
            else databasePrevious = new Rectangle(databaseNext.Left - gap - buttonWidth, top, buttonWidth, controlHeight);
            return true;
        }

        internal static int DatabasePageCount(int total, int pageSize)
        {
            if (total <= 0) return 0;
            if (pageSize <= 0) pageSize = AppConfig.DefaultDatabasePageSize;
            return (int)((total + (long)pageSize - 1) / pageSize);
        }

        internal static string DatabasePagingInfoText(int pageNumber, int pageSize, int total, int currentCount)
        {
            int pageCount = DatabasePageCount(total, pageSize);
            int shownPage = Math.Max(0, Math.Min(pageNumber, Math.Max(0, pageCount - 1)));
            return "第 " + (shownPage + 1) + "/" + Math.Max(1, pageCount) + " 页 · 本页 " + Math.Max(0, currentCount) + " 条";
        }

        private static string DatabasePageSizeLabel(int pageSize)
        {
            return pageSize + " 条/页";
        }

        private bool DatabaseHasNextPage()
        {
            return (long)(databasePageNumber + 1) * CurrentDatabasePageSize < categoryTotal;
        }

        private void PaintDatabasePaging(Graphics graphics)
        {
            if (databasePrevious.IsEmpty || databaseNext.IsEmpty) return;
            PaintDatabasePagingButton(graphics, databasePrevious, "上一页", databasePageNumber > 0, databasePagerHover == 0);
            PaintDatabasePagingButton(graphics, databaseNext, "下一页", DatabaseHasNextPage(), databasePagerHover == 1);
            PaintDatabasePageSizeButton(graphics);
            if (databasePageInfo.IsEmpty) return;
            using (SolidBrush secondary = new SolidBrush(Theme.TextSecondary))
                Draw.DrawStringCenter(graphics,
                    DatabasePagingInfoText(databasePageNumber, CurrentDatabasePageSize, categoryTotal, shownApps.Count),
                    Theme.CaptionFont, secondary, databasePageInfo);
        }

        /// <summary>分页按钮：不可用时置灰，悬停时加深底色，与顶栏按钮的反馈保持一致。</summary>
        private void PaintDatabasePagingButton(Graphics graphics, Rectangle bounds, string text, bool enabled, bool hover)
        {
            if (bounds.IsEmpty) return;
            int radius = Dpi(Theme.RadiusControl);
            using (SolidBrush fill = new SolidBrush(enabled ? (hover ? Theme.CardHover : Theme.Card) : Theme.SegmentBg))
                Draw.FillRoundedRect(graphics, fill, bounds, radius);
            using (Pen border = new Pen(enabled && hover ? Theme.ControlBorder : Theme.Separator, 1))
                Draw.DrawRoundedRect(graphics, border, bounds, radius);
            using (SolidBrush textBrush = new SolidBrush(enabled ? Theme.TextPrimary : Theme.TextTertiary))
                Draw.DrawStringCenter(graphics, text, Theme.ButtonFont, textBrush, bounds);
        }

        private void PaintDatabasePageSizeButton(Graphics graphics)
        {
            if (databasePageSize.IsEmpty) return;
            bool hover = databasePagerHover == 2;
            int radius = Dpi(Theme.RadiusControl);
            using (SolidBrush fill = new SolidBrush(hover ? Theme.CardHover : Theme.Card))
                Draw.FillRoundedRect(graphics, fill, databasePageSize, radius);
            using (Pen border = new Pen(hover ? Theme.ControlBorder : Theme.Separator, 1))
                Draw.DrawRoundedRect(graphics, border, databasePageSize, radius);
            Rectangle text = new Rectangle(databasePageSize.X + Dpi(10), databasePageSize.Y,
                Math.Max(0, databasePageSize.Width - Dpi(30)), databasePageSize.Height);
            using (SolidBrush primary = new SolidBrush(Theme.TextPrimary))
                Draw.DrawStringLeft(graphics, DatabasePageSizeLabel(CurrentDatabasePageSize), Theme.ButtonFont, primary, text);
            PaintDatabasePageSizeChevron(graphics, databasePageSize);
        }

        private void PaintDatabasePageSizeChevron(Graphics graphics, Rectangle bounds)
        {
            float centerX = bounds.Right - Dpi(12);
            float centerY = bounds.Top + bounds.Height / 2F + Dpi(1) / 2F;
            float half = Dpi(4);
            float drop = Dpi(2);
            using (Pen pen = new Pen(Theme.TextSecondary, Math.Max(1.4F, Dpi(3) / 2F)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                graphics.DrawLines(pen, new PointF[]
                {
                    new PointF(centerX - half, centerY - drop), new PointF(centerX, centerY + drop), new PointF(centerX + half, centerY - drop)
                });
            }
        }

        private void ShowDatabasePageSizeMenu()
        {
            MenuWindow menu = new MenuWindow(BuildDatabasePageSizeMenu(), 184);
            Point anchor = PointToScreen(new Point(databasePageSize.Left, databasePageSize.Top));
            menu.Location = FixLocation(new Point(anchor.X, anchor.Y - menu.Height - Dpi(4)), menu.Size);
            TrackTopBarMenu(menu, this);
            menu.FormClosed += delegate { databasePageSizeMenuClosedUtc = DateTime.UtcNow; };
            menu.Show(this);
        }

        private List<MenuWindow.MenuItem> BuildDatabasePageSizeMenu()
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            int current = CurrentDatabasePageSize;
            for (int i = 0; i < AppConfig.DatabasePageSizeOptions.Length; i++)
            {
                int size = AppConfig.DatabasePageSizeOptions[i];
                MenuWindow.MenuItem item = MkMenu(size + " 条/页"
                    + (size == AppConfig.DefaultDatabasePageSize ? "（默认）" : string.Empty),
                    delegate { SetDatabasePageSize(size); });
                item.Checked = size == current;
                items.Add(item);
            }
            return items;
        }

        /// <summary>切换每页条数后回到第一页；保存失败时保留数据库中的旧值与旧游标。</summary>
        private void SetDatabasePageSize(int pageSize)
        {
            pageSize = AppConfig.NormalizeDatabasePageSize(pageSize);
            if (pageSize == CurrentDatabasePageSize) return;
            config.DatabasePageSize = pageSize;
            if (!config.Save()) return;
            databasePageNumber = 0;
            databaseCursors.Clear();
            databaseContext = null;
            RefreshGrid();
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
            else if (!databasePageSize.IsEmpty && databasePageSize.Contains(location)) hover = 2;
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
                if (DatabaseHasNextPage()) { databasePageNumber++; RefreshGrid(); }
                return true;
            }
            if (!databasePageSize.IsEmpty && databasePageSize.Contains(e.Location))
            {
                // 菜单已展开时再次点按钮是收起；关闭后立刻重开会让点击落空，这里按关闭时间防抖。
                if (topBarMenu != null && !topBarMenu.IsDisposed && ReferenceEquals(topBarMenuOwner, this)) return true;
                if ((DateTime.UtcNow - databasePageSizeMenuClosedUtc).TotalMilliseconds < 250) return true;
                ShowDatabasePageSizeMenu();
                return true;
            }
            return false;
        }
    }
}
